using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Flimmer.Plugins;

namespace Flimmer.Core.Plugins;

/// <summary>plugin.json of a Flimmer plugin.</summary>
public sealed class PluginManifest
{
    public const string FileName = "plugin.json";

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string ApiVersion { get; set; } = "";
    /// <summary>Main DLL, relative to the plugin folder (e.g. "HalloWelt.dll").</summary>
    public string Entry { get; set; } = "";
    public List<string> Permissions { get; set; } = new();
    public string? Website { get; set; }

    private static readonly Regex IdRx = new("^[a-z0-9][a-z0-9._-]{1,62}[a-z0-9]$", RegexOptions.CultureInvariant);

    public Version ParsedVersion => ParseVersion(Version) ?? new Version(0, 0);

    public static Version? ParseVersion(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        var core = v.Split('-', '+')[0].Trim();
        if (!core.Contains('.')) core += ".0";
        return System.Version.TryParse(core, out var r) ? r : null;
    }

    /// <summary>Problems that make the manifest unusable (empty = fine). The API version is checked separately.</summary>
    public List<string> Problems()
    {
        var p = new List<string>();
        if (!IdRx.IsMatch(Id ?? "")) p.Add("\"id\" fehlt oder ist ungültig (nur a-z, 0-9, Punkt, Minus, Unterstrich; 3 bis 64 Zeichen, z. B. \"de.name.mein-plugin\")");
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 80) p.Add("\"name\" fehlt oder ist länger als 80 Zeichen");
        if (ParseVersion(Version) == null) p.Add($"\"version\" \"{Version}\" ist keine Versionsnummer (z. B. \"1.0.0\")");
        if (string.IsNullOrWhiteSpace(ApiVersion)) p.Add("\"apiVersion\" fehlt (z. B. \"" + PluginApi.Version + "\")");
        if (!IsSafeRelative(Entry) || !Entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) p.Add("\"entry\" muss der Name der Plugin-DLL sein (z. B. \"MeinPlugin.dll\")");
        foreach (var perm in Permissions)
            if (!Flimmer.Plugins.Permissions.All.Contains(perm)) p.Add($"unbekannte Berechtigung \"{perm}\" (bekannt: {string.Join(", ", Flimmer.Plugins.Permissions.All)})");
        return p;
    }

    public static bool IsSafeRelative(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (Path.IsPathRooted(path) || path.Contains(':')) return false;
        return !path.Replace('\\', '/').Split('/').Any(s => s == "..");
    }

    public static PluginManifest Parse(string json)
    {
        var m = JsonSerializer.Deserialize<PluginManifest>(json, Json.Options) ?? throw new InvalidDataException("plugin.json ist leer");
        m.Permissions = m.Permissions?.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim().ToLowerInvariant()).Distinct().ToList() ?? new();
        return m;
    }

    public static PluginManifest Load(string folder) => Parse(File.ReadAllText(Path.Combine(folder, FileName)));

    public PluginInfo ToInfo() => new(Id, Name, Version, Author, Description, Website, Permissions.AsReadOnly());
}

/// <summary>A plugin package (.flimmer-plugin = zip with plugin.json at the top, or in one single top folder).</summary>
public sealed class PluginPackage
{
    public const long MaxUnpackedBytes = 500L * 1024 * 1024;
    public const int MaxEntries = 5000;

    public PluginManifest Manifest { get; }
    public string SourceFile { get; }
    private readonly string _prefix;

    private PluginPackage(PluginManifest manifest, string file, string prefix)
    {
        Manifest = manifest;
        SourceFile = file;
        _prefix = prefix;
    }

    /// <summary>Reads and checks a package. Throws InvalidDataException with a German message when something is wrong.</summary>
    public static PluginPackage Open(string file)
    {
        using var zip = OpenZip(file);
        var entries = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name) || e.FullName.EndsWith('/')).ToList();
        if (entries.Count > MaxEntries) throw new InvalidDataException($"Das Paket hat zu viele Dateien ({entries.Count}).");
        long total = 0;
        foreach (var e in zip.Entries)
        {
            if (!PluginManifest.IsSafeRelative(e.FullName.TrimEnd('/')) && e.FullName.TrimEnd('/').Length > 0)
                throw new InvalidDataException($"Das Paket enthält einen unerlaubten Pfad: {e.FullName}");
            total += e.Length;
        }
        if (total > MaxUnpackedBytes) throw new InvalidDataException("Das Paket ist entpackt größer als 500 MB.");

        // plugin.json at the top, or inside exactly one top folder
        var prefix = "";
        var top = Find(zip, PluginManifest.FileName);
        if (top == null)
        {
            var folders = zip.Entries.Select(e => Norm(e.FullName)).Where(n => n.Contains('/')).Select(n => n[..(n.IndexOf('/') + 1)]).Distinct().ToList();
            if (folders.Count == 1) { prefix = folders[0]; top = Find(zip, prefix + PluginManifest.FileName); }
        }
        if (top == null) throw new InvalidDataException("Im Paket fehlt die Datei plugin.json. Ist das wirklich ein Flimmer-Plugin?");
        PluginManifest m;
        using (var r = new StreamReader(top.Open())) m = PluginManifest.Parse(r.ReadToEnd());
        var problems = m.Problems();
        if (problems.Count > 0) throw new InvalidDataException("plugin.json: " + string.Join("; ", problems));
        if (Find(zip, prefix + Norm(m.Entry)) == null) throw new InvalidDataException($"Die Plugin-DLL \"{m.Entry}\" fehlt im Paket.");
        return new PluginPackage(m, file, prefix);
    }

    // some zip tools write backslashes into the names
    private static string Norm(string name) => name.Replace('\\', '/');

    private static ZipArchiveEntry? Find(ZipArchive zip, string name) =>
        zip.Entries.FirstOrDefault(e => string.Equals(Norm(e.FullName), name, StringComparison.OrdinalIgnoreCase));

    private static ZipArchive OpenZip(string file)
    {
        try { return ZipFile.OpenRead(file); }
        catch (InvalidDataException) { throw new InvalidDataException("Die Datei ist kein Plugin-Paket (kein ZIP)."); }
    }

    /// <summary>Unpacks into an empty folder (created here).</summary>
    public void ExtractTo(string folder)
    {
        Directory.CreateDirectory(folder);
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        using var zip = OpenZip(SourceFile);
        foreach (var e in zip.Entries)
        {
            var name = Norm(e.FullName);
            if (!name.StartsWith(_prefix, StringComparison.Ordinal)) continue;
            var rel = name[_prefix.Length..];
            if (rel.Length == 0) continue;
            var target = Path.GetFullPath(Path.Combine(folder, rel));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"unerlaubter Pfad: {e.FullName}");
            if (rel.EndsWith('/')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            e.ExtractToFile(target, overwrite: true);
        }
    }
}
