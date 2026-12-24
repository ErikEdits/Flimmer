using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Flimmer.Services;

/// <summary>What is stored next to a downloaded trailer.</summary>
/// <param name="Key">YouTube id.</param>
/// <param name="Name">Trailer title.</param>
/// <param name="Title">Movie or series name (for the admin page).</param>
/// <param name="CheckedUtc">When the item was last looked at.</param>
/// <param name="NotFound">True when TMDb had no official trailer (checked again after 30 days).</param>
/// <param name="Failed">Last download error, if any.</param>
public sealed record TrailerInfo(string? Key, string? Name, string Title, DateTime CheckedUtc, bool NotFound, string? Failed);

/// <summary>
/// Trailers downloaded to the server (when the admin chose "download" instead of "stream"):
/// one official trailer per movie and series, stored in the plugin's own folder and removed again
/// as soon as the movie or series is no longer in the library.
/// </summary>
public sealed partial class TrailerDownloads
{
    private static readonly TimeSpan NotFoundRetry = TimeSpan.FromDays(30);
    private static readonly TimeSpan FailedRetry = TimeSpan.FromDays(3);
    private readonly IApplicationPaths _paths;
    private readonly ILibraryManager _library;
    private readonly IMediaEncoder _encoder;
    private readonly TmdbService _tmdb;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<TrailerDownloads> _logger;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly Channel<Guid> _queue = Channel.CreateUnbounded<Guid>();

    /// <summary>Initializes a new instance of the <see cref="TrailerDownloads"/> class.</summary>
    /// <param name="paths">Application paths.</param>
    /// <param name="library">Library manager.</param>
    /// <param name="encoder">Media encoder (for Jellyfin's ffmpeg).</param>
    /// <param name="tmdb">TMDb service.</param>
    /// <param name="http">HTTP client factory.</param>
    /// <param name="logger">Logger.</param>
    public TrailerDownloads(IApplicationPaths paths, ILibraryManager library, IMediaEncoder encoder, TmdbService tmdb, IHttpClientFactory http, ILogger<TrailerDownloads> logger)
    {
        _paths = paths;
        _library = library;
        _encoder = encoder;
        _tmdb = tmdb;
        _http = http;
        _logger = logger;
    }

    private static Configuration.PluginConfiguration Config => Plugin.Instance?.Configuration ?? new Configuration.PluginConfiguration();

    /// <summary>Gets a value indicating whether trailers are downloaded to the server.</summary>
    public static bool Enabled => Config.EnableTrailers && string.Equals(Config.TrailerMode, "download", StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets the folder with one sub folder per movie/series.</summary>
    public string Folder
    {
        get
        {
            var custom = Config.TrailerFolder?.Trim();
            var dir = string.IsNullOrEmpty(custom) ? Path.Combine(_paths.DataPath, "flimmer", "trailers") : custom;
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private string ToolsFolder => Directory.CreateDirectory(Path.Combine(_paths.DataPath, "flimmer", "tools")).FullName;

    private static string OwnToolName => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "yt-dlp.exe" : "yt-dlp";

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    private static partial Regex YouTubeId();

    private string Dir(Guid id) => Path.Combine(Folder, id.ToString("N"));

    /// <summary>Gets the downloaded trailer file of a movie or series, or null.</summary>
    /// <param name="rootId">Movie or series id.</param>
    /// <returns>Path or null.</returns>
    public string? File(Guid rootId)
    {
        var f = Path.Combine(Dir(rootId), "trailer.mp4");
        return System.IO.File.Exists(f) ? f : null;
    }

    /// <summary>Reads the stored info of a movie or series.</summary>
    /// <param name="rootId">Movie or series id.</param>
    /// <returns>Info or null.</returns>
    public TrailerInfo? Info(Guid rootId)
    {
        try
        {
            var f = Path.Combine(Dir(rootId), "info.json");
            return System.IO.File.Exists(f) ? JsonSerializer.Deserialize<TrailerInfo>(System.IO.File.ReadAllText(f)) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void WriteInfo(Guid id, TrailerInfo info)
    {
        Directory.CreateDirectory(Dir(id));
        System.IO.File.WriteAllText(Path.Combine(Dir(id), "info.json"), JsonSerializer.Serialize(info));
    }

    /// <summary>Removes everything stored for a movie or series.</summary>
    /// <param name="rootId">Movie or series id.</param>
    public void Delete(Guid rootId)
    {
        var d = Dir(rootId);
        if (!Directory.Exists(d))
        {
            return;
        }

        try
        {
            Directory.Delete(d, true);
            _logger.LogInformation("Flimmer: removed trailer of {Id}", rootId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Flimmer: could not remove trailer folder {Dir}", d);
        }
    }

    /// <summary>Gets the number and total size of downloaded trailers.</summary>
    /// <returns>Count and bytes.</returns>
    public (int Count, long Bytes) Stats()
    {
        var files = Directory.EnumerateFiles(Folder, "trailer.mp4", SearchOption.AllDirectories).Select(f => new FileInfo(f)).ToList();
        return (files.Count, files.Sum(f => f.Length));
    }

    // ------------------------------------------------------------ yt-dlp

    /// <summary>Gets the yt-dlp program to use: the configured path, the plugin's own copy, or the one on PATH.</summary>
    /// <returns>Program path or name.</returns>
    public string YtDlp()
    {
        var configured = Config.YtDlpPath?.Trim();
        if (!string.IsNullOrEmpty(configured))
        {
            return configured;
        }

        var own = Path.Combine(ToolsFolder, OwnToolName);
        return System.IO.File.Exists(own) ? own : "yt-dlp";
    }

    private static string DenoName => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "deno.exe" : "deno";

    /// <summary>Gets the plugin's own deno (JavaScript runtime yt-dlp needs for YouTube), or null.</summary>
    /// <returns>Path or null.</returns>
    public string? Deno()
    {
        var own = Path.Combine(ToolsFolder, DenoName);
        return System.IO.File.Exists(own) ? own : null;
    }

    /// <summary>Gets the deno version (own copy or PATH), or null.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Version or null.</returns>
    public async Task<string?> DenoVersionAsync(CancellationToken ct)
    {
        var (code, output) = await RunAsync(Deno() ?? "deno", new[] { "--version" }, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        return code == 0 ? output.Trim().Split('\n').FirstOrDefault()?.Replace("deno ", string.Empty, StringComparison.Ordinal).Split(' ')[0] : null;
    }

    /// <summary>Gets the yt-dlp version, or null when it cannot be started.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Version text or null.</returns>
    public async Task<string?> YtDlpVersionAsync(CancellationToken ct)
    {
        var (code, output) = await RunAsync(YtDlp(), new[] { "--version" }, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        return code == 0 ? output.Trim().Split('\n').LastOrDefault()?.Trim() : null;
    }

    private Task? _install;

    /// <summary>Gets a value indicating whether yt-dlp/deno are being downloaded right now.</summary>
    public bool Installing => _install is { IsCompleted: false };

    /// <summary>Gets the error of the last tool download, if it failed.</summary>
    public string? InstallError { get; private set; }

    /// <summary>Starts downloading yt-dlp and deno in the background (slow connections take minutes).</summary>
    /// <returns>False when a download is already running.</returns>
    public bool StartInstall()
    {
        lock (_one)
        {
            if (Installing)
            {
                return false;
            }

            InstallError = null;
            _install = Task.Run(async () =>
            {
                try
                {
                    await InstallYtDlpAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    InstallError = ex.Message;
                    _logger.LogWarning(ex, "Flimmer: yt-dlp/deno download failed");
                }
            });
            return true;
        }
    }

    /// <summary>Downloads the official yt-dlp release into the plugin's tools folder (admin button).</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The installed version.</returns>
    public async Task<string?> InstallYtDlpAsync(CancellationToken ct)
    {
        var asset = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "yt-dlp.exe"
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "yt-dlp_macos"
            : RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "yt-dlp_linux_aarch64" : "yt-dlp_linux";
        var target = Path.Combine(ToolsFolder, OwnToolName);
        var tmp = target + ".part";
        using (var client = _http.CreateClient())
        {
            client.Timeout = TimeSpan.FromMinutes(30);
            using var resp = await client.GetAsync("https://github.com/yt-dlp/yt-dlp/releases/latest/download/" + asset, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using var fs = System.IO.File.Create(tmp);
            await resp.Content.CopyToAsync(fs, ct).ConfigureAwait(false);
        }

        System.IO.File.Move(tmp, target, true);
        MakeExecutable(target);
        _logger.LogInformation("Flimmer: yt-dlp installed to {Path}", target);

        // deno: YouTube only hands out the video data after a JavaScript challenge that yt-dlp solves with deno
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64" : "x86_64";
        var denoAsset = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? $"deno-{arch}-pc-windows-msvc.zip"
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? $"deno-{arch}-apple-darwin.zip"
            : $"deno-{arch}-unknown-linux-gnu.zip";
        var zip = Path.Combine(ToolsFolder, "deno.zip");
        using (var client = _http.CreateClient())
        {
            client.Timeout = TimeSpan.FromMinutes(30);
            using var resp = await client.GetAsync("https://github.com/denoland/deno/releases/latest/download/" + denoAsset, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using var fs = System.IO.File.Create(zip);
            await resp.Content.CopyToAsync(fs, ct).ConfigureAwait(false);
        }

        using (var archive = System.IO.Compression.ZipFile.OpenRead(zip))
        {
            var entry = archive.Entries.FirstOrDefault(e => e.Name == DenoName) ?? throw new IOException("deno not found in " + denoAsset);
            System.IO.Compression.ZipFileExtensions.ExtractToFile(entry, Path.Combine(ToolsFolder, DenoName), true);
        }

        System.IO.File.Delete(zip);
        MakeExecutable(Path.Combine(ToolsFolder, DenoName));
        _logger.LogInformation("Flimmer: deno installed to {Path}", ToolsFolder);
        return await YtDlpVersionAsync(ct).ConfigureAwait(false);
    }

    private static void MakeExecutable(string file)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            System.IO.File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    private static async Task<(int Code, string Output)> RunAsync(string exe, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        Process? p;
        try
        {
            p = Process.Start(psi);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }

        if (p is null)
        {
            return (-1, "not started");
        }

        using (p)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            var stdout = p.StandardOutput.ReadToEndAsync(cts.Token);
            var stderr = p.StandardError.ReadToEndAsync(cts.Token);
            try
            {
                await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    p.Kill(true);
                }
                catch (InvalidOperationException)
                {
                }

                throw;
            }

            var output = await stdout.ConfigureAwait(false) + await stderr.ConfigureAwait(false);
            return (p.ExitCode, output);
        }
    }

    // ------------------------------------------------------------ downloading

    /// <summary>Loads the trailer of one movie or series if it has none yet.</summary>
    /// <param name="root">Movie or series.</param>
    /// <param name="force">Ignore the "not found" and "failed" waiting times.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>True when a new trailer was downloaded.</returns>
    public async Task<bool> EnsureAsync(BaseItem root, bool force, CancellationToken ct)
    {
        if (root is not (Movie or Series) || File(root.Id) is not null)
        {
            return false;
        }

        var info = Info(root.Id);
        if (!force && info is not null)
        {
            var wait = info.NotFound ? NotFoundRetry : info.Failed is not null ? FailedRetry : TimeSpan.Zero;
            if (DateTime.UtcNow - info.CheckedUtc < wait)
            {
                return false;
            }
        }

        var trailers = await _tmdb.GetTrailersAsync(root, ct).ConfigureAwait(false);
        var pick = trailers.Where(t => t.Official && t.Type == "Trailer").Concat(trailers.Where(t => t.Official)).Concat(trailers)
            .FirstOrDefault(t => string.Equals(t.Site, "YouTube", StringComparison.OrdinalIgnoreCase) && YouTubeId().IsMatch(t.Key));
        if (pick is null)
        {
            WriteInfo(root.Id, new TrailerInfo(null, null, root.Name, DateTime.UtcNow, true, null));
            return false;
        }

        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var dir = Dir(root.Id);
            Directory.CreateDirectory(dir);
            var tmp = Path.Combine(dir, "download.mp4");
            foreach (var old in Directory.EnumerateFiles(dir, "download*"))
            {
                System.IO.File.Delete(old);
            }

            var h = Math.Clamp(Config.TrailerMaxHeight, 360, 2160);
            var args = new List<string>
            {
                "--no-playlist", "--no-progress", "--no-warnings", "--no-mtime", "--no-cache-dir",
                "-f", $"bv*[height<={h}][vcodec^=avc1]+ba[ext=m4a]/b[height<={h}][ext=mp4]/bv*[height<={h}]+ba/b[height<={h}]/b",
                "--merge-output-format", "mp4",
                "-o", tmp,
            };
            if (Deno() is { } deno)
            {
                args.Add("--js-runtimes");
                args.Add("deno:" + deno);
            }

            var ffmpeg = _encoder.EncoderPath;
            if (!string.IsNullOrEmpty(ffmpeg) && System.IO.File.Exists(ffmpeg))
            {
                args.Add("--ffmpeg-location");
                args.Add(ffmpeg);
            }

            args.Add("https://www.youtube.com/watch?v=" + pick.Key);
            var (code, output) = await RunAsync(YtDlp(), args, TimeSpan.FromMinutes(15), ct).ConfigureAwait(false);
            if (code != 0 || !System.IO.File.Exists(tmp))
            {
                var error = output.Trim().Split('\n').LastOrDefault()?.Trim() ?? "yt-dlp failed";
                _logger.LogWarning("Flimmer: trailer of {Name} not downloaded: {Error}", root.Name, error);
                foreach (var old in Directory.EnumerateFiles(dir, "download*"))
                {
                    System.IO.File.Delete(old);
                }

                WriteInfo(root.Id, new TrailerInfo(pick.Key, pick.Name, root.Name, DateTime.UtcNow, false, error.Length > 300 ? error[..300] : error));
                return false;
            }

            System.IO.File.Move(tmp, Path.Combine(dir, "trailer.mp4"), true);
            WriteInfo(root.Id, new TrailerInfo(pick.Key, pick.Name, root.Name, DateTime.UtcNow, false, null));
            _logger.LogInformation("Flimmer: trailer of {Name} downloaded ({Key})", root.Name, pick.Key);
            return true;
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>Removes trailers whose movie or series is gone, or all of them when downloading is off.</summary>
    /// <returns>Number of removed folders.</returns>
    public int CleanUp()
    {
        var removed = 0;
        foreach (var d in Directory.EnumerateDirectories(Folder))
        {
            if (!Guid.TryParseExact(Path.GetFileName(d), "N", out var id))
            {
                continue;
            }

            if (!Enabled || _library.GetItemById(id) is not (Movie or Series))
            {
                Delete(id);
                removed++;
            }
        }

        return removed;
    }

    /// <summary>All movies and series of the server.</summary>
    /// <returns>Items.</returns>
    public IReadOnlyList<BaseItem> Roots() => _library.GetItemList(new InternalItemsQuery
    {
        IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Series },
        IsVirtualItem = false,
        Recursive = true,
    });

    /// <summary>Queues a newly added movie or series.</summary>
    /// <param name="id">Item id.</param>
    public void Enqueue(Guid id) => _queue.Writer.TryWrite(id);

    /// <summary>Works through newly added items (one after the other, with a pause between them).</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task RunQueueAsync(CancellationToken ct)
    {
        await foreach (var id in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            if (!Enabled)
            {
                continue;
            }

            try
            {
                // wait a little: right after a scan the metadata (TMDb id) may still be coming in
                await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                if (_library.GetItemById(id) is { } item && await EnsureAsync(item, false, ct).ConfigureAwait(false))
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Flimmer: trailer for new item {Id}", id);
            }
        }
    }
}

/// <summary>Follows the library: new movies/series get their trailer, removed ones lose it.</summary>
public sealed class TrailerLibraryWatcher : IHostedService
{
    private readonly ILibraryManager _library;
    private readonly TrailerDownloads _trailers;
    private CancellationTokenSource? _cts;

    /// <summary>Initializes a new instance of the <see cref="TrailerLibraryWatcher"/> class.</summary>
    /// <param name="library">Library manager.</param>
    /// <param name="trailers">Trailer downloads.</param>
    public TrailerLibraryWatcher(ILibraryManager library, TrailerDownloads trailers)
    {
        _library = library;
        _trailers = trailers;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _library.ItemAdded += OnAdded;
        _library.ItemRemoved += OnRemoved;
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => _trailers.RunQueueAsync(_cts.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _library.ItemAdded -= OnAdded;
        _library.ItemRemoved -= OnRemoved;
        _cts?.Cancel();
        return Task.CompletedTask;
    }

    private void OnAdded(object? sender, ItemChangeEventArgs e)
    {
        if (TrailerDownloads.Enabled && e.Item is Movie or Series)
        {
            _trailers.Enqueue(e.Item.Id);
        }
    }

    private void OnRemoved(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is Movie or Series)
        {
            _trailers.Delete(e.Item.Id);
        }
    }
}

/// <summary>Daily task (Dashboard → Scheduled tasks): download missing trailers, remove those of deleted titles.</summary>
public sealed class TrailerTask : IScheduledTask
{
    private readonly TrailerDownloads _trailers;
    private readonly ILogger<TrailerTask> _logger;

    /// <summary>Initializes a new instance of the <see cref="TrailerTask"/> class.</summary>
    /// <param name="trailers">Trailer downloads.</param>
    /// <param name="logger">Logger.</param>
    public TrailerTask(TrailerDownloads trailers, ILogger<TrailerTask> logger)
    {
        _trailers = trailers;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Flimmer: Trailer auf den Server laden";

    /// <inheritdoc />
    public string Key => "FlimmerTrailerDownloads";

    /// <inheritdoc />
    public string Description => "Lädt für Filme und Serien je einen offiziellen Trailer auf den Server (wenn im Plugin „Auf den Server laden“ gewählt ist) und entfernt Trailer von Titeln, die es nicht mehr gibt.";

    /// <inheritdoc />
    public string Category => "Flimmer";

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => new[]
    {
        new TaskTriggerInfo { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(4).Ticks },
    };

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var removed = _trailers.CleanUp();
        if (removed > 0)
        {
            _logger.LogInformation("Flimmer: {Count} trailer folders removed", removed);
        }

        if (!TrailerDownloads.Enabled)
        {
            progress.Report(100);
            return;
        }

        var roots = _trailers.Roots().Where(r => _trailers.File(r.Id) is null).ToList();
        var limit = Math.Clamp(Plugin.Instance?.Configuration.TrailerMaxPerRun ?? 30, 1, 500);
        var done = 0;
        for (var i = 0; i < roots.Count && done < limit; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await _trailers.EnsureAsync(roots[i], false, cancellationToken).ConfigureAwait(false))
                {
                    done++;
                    await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Flimmer: trailer of {Name}", roots[i].Name);
            }

            progress.Report(100.0 * (i + 1) / roots.Count);
        }

        _logger.LogInformation("Flimmer: {Count} trailers downloaded", done);
        progress.Report(100);
    }
}
