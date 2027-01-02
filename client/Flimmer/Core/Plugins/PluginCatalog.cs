using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Flimmer.Plugins;

namespace Flimmer.Core.Plugins;

/// <summary>One version of a plugin in a catalog (katalog.json).</summary>
public sealed class CatalogVersion
{
    public string Version { get; set; } = "";
    public string ApiVersion { get; set; } = "";
    public string Url { get; set; } = "";
    public string? Sha256 { get; set; }
    public string? Changelog { get; set; }
    public DateTime? Timestamp { get; set; }
}

/// <summary>One plugin in a catalog.</summary>
public sealed class CatalogPlugin
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Author { get; set; } = "";
    public string? Website { get; set; }
    public string? ImageUrl { get; set; }
    public List<string> Permissions { get; set; } = new();
    public List<CatalogVersion> Versions { get; set; } = new();

    /// <summary>Set by Flimmer: the catalog this came from.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Repository { get; set; } = "";

    /// <summary>Newest version that runs with this Flimmer, or null.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public CatalogVersion? Best => Versions
        .Where(v => PluginApi.IsCompatible(v.ApiVersion, out _) && PluginManifest.ParseVersion(v.Version) != null)
        .OrderByDescending(v => PluginManifest.ParseVersion(v.Version))
        .FirstOrDefault();

    [System.Text.Json.Serialization.JsonIgnore]
    public CatalogVersion? Newest => Versions.Where(v => PluginManifest.ParseVersion(v.Version) != null).OrderByDescending(v => PluginManifest.ParseVersion(v.Version)).FirstOrDefault();
}

/// <summary>
/// Plugin catalogs ("repositories", like plugin repositories in Jellyfin): a JSON list of plugins with download
/// addresses and sha256 checksums. The user adds the addresses; an own app can build some in (Branding.PluginRepositories).
/// </summary>
public static class PluginCatalog
{
    public const long MaxCatalogBytes = 5L * 1024 * 1024;
    public const long MaxPackageBytes = 200L * 1024 * 1024;

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"{Branding.AppName}/{JellyfinApi.ClientVersion}");
        return c;
    }

    public static IReadOnlyList<string> BuiltIn => Branding.PluginRepositories;

    public static IEnumerable<string> Repositories => BuiltIn.Concat(PluginManager.State.Repositories).Distinct(StringComparer.OrdinalIgnoreCase);

    public static bool IsValidUrl(string url, out bool insecure)
    {
        insecure = false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp)) return false;
        insecure = u.Scheme == Uri.UriSchemeHttp;
        return true;
    }

    public static bool AddRepository(string url)
    {
        url = url.Trim();
        if (Repositories.Contains(url, StringComparer.OrdinalIgnoreCase)) return false;
        PluginManager.State.Repositories.Add(url);
        Json.Save(Path.Combine(PluginManager.Folder, "plugins.json"), PluginManager.State);
        Log.Info($"plugin repository added: {url}");
        return true;
    }

    public static void RemoveRepository(string url)
    {
        if (PluginManager.State.Repositories.RemoveAll(r => string.Equals(r, url, StringComparison.OrdinalIgnoreCase)) == 0) return;
        Json.Save(Path.Combine(PluginManager.Folder, "plugins.json"), PluginManager.State);
        Log.Info($"plugin repository removed: {url}");
    }

    /// <summary>Reads all catalogs. Errors per catalog come back as (url, message).</summary>
    public static async Task<(List<CatalogPlugin> plugins, List<(string repo, string error)> errors)> LoadAsync(CancellationToken ct = default)
    {
        var plugins = new List<CatalogPlugin>();
        var errors = new List<(string, string)>();
        foreach (var repo in Repositories.ToList())
        {
            try
            {
                var list = await LoadOneAsync(repo, ct);
                foreach (var p in list)
                {
                    if (string.IsNullOrWhiteSpace(p.Id) || plugins.Any(x => x.Id == p.Id)) continue; // the first catalog wins
                    p.Repository = repo;
                    plugins.Add(p);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Log.Warn($"plugin catalog {repo}: {ex.Message}");
                errors.Add((repo, ex.Message));
            }
        }
        return (plugins.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList(), errors);
    }

    public static async Task<List<CatalogPlugin>> LoadOneAsync(string url, CancellationToken ct = default)
    {
        using var res = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        res.EnsureSuccessStatusCode();
        var bytes = await ReadLimitedAsync(res, MaxCatalogBytes, ct);
        return JsonSerializer.Deserialize<List<CatalogPlugin>>(bytes, Json.Options) ?? new();
    }

    private static async Task<byte[]> ReadLimitedAsync(HttpResponseMessage res, long max, CancellationToken ct)
    {
        if (res.Content.Headers.ContentLength > max) throw new InvalidDataException($"zu groß ({res.Content.Headers.ContentLength / 1024} KB)");
        await using var s = await res.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        int n;
        while ((n = await s.ReadAsync(buf, ct)) > 0)
        {
            ms.Write(buf, 0, n);
            if (ms.Length > max) throw new InvalidDataException("zu groß");
        }
        return ms.ToArray();
    }

    /// <summary>Downloads a version, checks the checksum and the package. The caller installs it (after asking the user).</summary>
    public static async Task<PluginPackage> DownloadAsync(CatalogPlugin plugin, CatalogVersion version, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(version.Sha256)) throw new InvalidDataException(Loc.T("Plg.CatNoHash"));
        if (!IsValidUrl(version.Url, out _)) throw new InvalidDataException("url: " + version.Url);
        var dir = Paths.Ensure(Path.Combine(PluginManager.Folder, ".download"));
        var file = Path.Combine(dir, $"{plugin.Id}_{version.Version}_{Guid.NewGuid().ToString("N")[..6]}.flimmer-plugin");
        Log.Info($"plugin download: {plugin.Id} {version.Version} from {version.Url}");
        using (var res = await Http.GetAsync(version.Url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            res.EnsureSuccessStatusCode();
            var bytes = await ReadLimitedAsync(res, MaxPackageBytes, ct);
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            if (!string.Equals(hash, version.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                Log.Warn($"plugin download {plugin.Id}: sha256 {hash} but the catalog says {version.Sha256}");
                throw new InvalidDataException(Loc.T("Plg.CatHashMismatch"));
            }
            await File.WriteAllBytesAsync(file, bytes, ct);
        }
        var pkg = PluginPackage.Open(file);
        if (pkg.Manifest.Id != plugin.Id || PluginManifest.ParseVersion(pkg.Manifest.Version) != PluginManifest.ParseVersion(version.Version))
            throw new InvalidDataException(string.Format(Loc.T("Plg.CatWrongPackage"), $"{pkg.Manifest.Id} {pkg.Manifest.Version}"));
        return pkg;
    }

    public static void CleanDownloads()
    {
        try
        {
            var dir = Path.Combine(PluginManager.Folder, ".download");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch { }
    }

    /// <summary>Installed plugins with a newer compatible version in a catalog.</summary>
    public static List<(LoadedPlugin installed, CatalogPlugin entry, CatalogVersion version)> Updates(IEnumerable<CatalogPlugin> catalog)
    {
        var list = new List<(LoadedPlugin, CatalogPlugin, CatalogVersion)>();
        foreach (var c in catalog)
        {
            if (PluginManager.Find(c.Id) is not { IsDev: false } p || c.Best is not { } best) continue;
            var have = PluginManifest.ParseVersion(p.PendingVersion ?? p.Manifest.Version);
            if (PluginManifest.ParseVersion(best.Version) > have) list.Add((p, c, best));
        }
        return list;
    }

    /// <summary>Once after start: tells the user about plugin updates (tray message).</summary>
    public static async Task CheckUpdatesQuietlyAsync()
    {
        if (!Repositories.Any() || !PluginManager.Plugins.Any(p => !p.IsDev)) return;
        try
        {
            var (catalog, _) = await LoadAsync();
            var updates = Updates(catalog);
            if (updates.Count == 0) return;
            Log.Info("plugin updates: " + string.Join(", ", updates.Select(u => $"{u.installed.Id} {u.version.Version}")));
            App.Tray?.Notify(Loc.T("Plg.UpdatesTitle"), string.Format(Loc.T("Plg.UpdatesText"), string.Join(", ", updates.Select(u => u.installed.Name))));
        }
        catch (Exception ex) { Log.Warn("plugin update check: " + ex.Message); }
    }
}
