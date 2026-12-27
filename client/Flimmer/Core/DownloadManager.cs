using System.Text.Json;
using System.Diagnostics;
using System.IO;
using System.Net.Http;

namespace Flimmer.Core;

/// <summary>Download queue: resumable (HTTP range + .part files), bandwidth limit, parallel limit, size limit, metered check.</summary>
public static class DownloadManager
{
    private static readonly Dictionary<string, CancellationTokenSource> Running = new();
    private static readonly object Gate = new();
    private static readonly HttpClient ImageHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static Timer? _timer;
    public static bool Paused { get; set; }

    public static event Action<DownloadEntry>? Progress;
    public static event Action<DownloadEntry>? Completed;

    public static void Start()
    {
        _timer ??= new Timer(_ => Pump(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5));
    }

    public static void Stop()
    {
        lock (Gate)
        {
            foreach (var c in Running.Values) c.Cancel();
            Running.Clear();
        }
    }

    // ------------------------------------------------------------ queue api

    public static async Task EnqueueAsync(BaseItem item, string? quality = null, DateTime? notBefore = null)
    {
        var api = AppState.Api ?? throw new InvalidOperationException("not logged in");
        if (OfflineStore.Get(item.Id) is { State: not DownloadState.Failed }) return;
        var full = item.MediaSources.Count > 0 ? item : await api.GetItemAsync(item.Id);
        var source = full.MediaSources.FirstOrDefault();
        var isBook = full.Type == "Book";
        if (isBook) source ??= new MediaSource { Id = full.Id, Path = full.Path, Container = full.Container };
        if (source == null) throw new ApiException(Loc.T("Dl.NoMedia"));

        quality ??= AppState.Prefs.DownloadQuality;
        var isAudio = full.Type == "Audio";
        if (isAudio || isBook) quality = "original"; // songs and books: always the file itself
        var ext = quality == "original" ? (Path.GetExtension(source.Path ?? "") is { Length: > 1 } e ? e : "." + (source.Container ?? "mkv").Split(',')[0]) : ".mkv";
        var folder = TargetFolder(full);
        var file = Path.Combine(folder, Sanitize(FileTitle(full)) + ext);

        // Series metadata for the offline library
        if (full.IsEpisode && full.SeriesId != null && !OfflineStore.Data.Series.ContainsKey(full.SeriesId))
        {
            try
            {
                var series = await api.GetItemAsync(full.SeriesId);
                var sp = await SaveImageAsync(api.ImageUrl(series.Id, "Primary", series.ImageTags.GetValueOrDefault("Primary"), 450), Path.Combine(folder, "..", "poster.jpg"));
                var sb = series.BackdropImageTags.Count > 0 ? await SaveImageAsync(api.ImageUrl(series.Id, "Backdrop", series.BackdropImageTags[0], null, 1280), Path.Combine(folder, "..", "backdrop.jpg")) : null;
                OfflineStore.Mutate(d => d.Series[series.Id] = new OfflineSeries { Item = series, PosterPath = sp, BackdropPath = sb });
            }
            catch (Exception ex) { Log.Warn("series meta: " + ex.Message); }
        }

        // Album metadata + cover (shared by all songs of the album) and the song's lyrics
        if (isAudio && full.AlbumId != null && !OfflineStore.Data.Albums.ContainsKey(full.AlbumId))
        {
            try
            {
                var album = await api.GetItemAsync(full.AlbumId);
                var cover = await SaveImageAsync(album.ImageTags.ContainsKey("Primary") ? api.ImageUrl(album.Id, "Primary", album.ImageTags["Primary"], 600) : null, Path.Combine(folder, "cover.jpg"));
                OfflineStore.Mutate(d => d.Albums[album.Id] = new OfflineSeries { Item = album, PosterPath = cover });
            }
            catch (Exception ex) { Log.Warn("album meta: " + ex.Message); }
        }
        if (isAudio && full.HasLyrics == true)
        {
            try
            {
                var lyrics = await api.GetLyricsAsync(full.Id);
                await File.WriteAllTextAsync(Path.ChangeExtension(file, ".lyrics.json"), JsonSerializer.Serialize(lyrics));
            }
            catch (Exception ex) { Log.Warn("lyrics: " + ex.Message); }
        }

        var poster = isAudio ? (full.AlbumId != null ? OfflineStore.Data.Albums.GetValueOrDefault(full.AlbumId)?.PosterPath : null) : await SaveImageAsync(
            full.ImageTags.ContainsKey("Primary") ? api.ImageUrl(full.Id, "Primary", full.ImageTags["Primary"], 450) : null,
            Path.ChangeExtension(file, ".poster.jpg"));
        var backdrop = !isAudio && full.BackdropImageTags.Count > 0
            ? await SaveImageAsync(api.ImageUrl(full.Id, "Backdrop", full.BackdropImageTags[0], null, 1280), Path.ChangeExtension(file, ".backdrop.jpg"))
            : null;

        var entry = new DownloadEntry
        {
            ItemId = full.Id,
            Item = full,
            MediaSourceId = source.Id,
            Quality = quality,
            FilePath = file,
            TotalBytes = quality == "original" ? source.Size ?? 0 : 0,
            PosterPath = poster,
            BackdropPath = backdrop,
            NotBeforeLocal = notBefore,
            Order = OfflineStore.Data.Downloads.Count == 0 ? 0 : OfflineStore.Data.Downloads.Values.Max(x => x.Order) + 1,
        };
        OfflineStore.Mutate(d => d.Downloads[full.Id] = entry);
        Log.Info($"Queued download {full.Name} ({quality})");
        Pump();
    }

    public static async Task EnqueueManyAsync(IEnumerable<BaseItem> items, string? quality = null)
    {
        foreach (var i in items)
        {
            try { await EnqueueAsync(i, quality); }
            catch (Exception ex) { Log.Warn($"enqueue {i.Name}: {ex.Message}"); }
        }
    }

    public static void Pause(string itemId)
    {
        Cancel(itemId);
        OfflineStore.Mutate(d => { if (d.Downloads.TryGetValue(itemId, out var e) && e.State != DownloadState.Done) e.State = DownloadState.Paused; });
    }

    public static void Resume(string itemId)
    {
        OfflineStore.Mutate(d => { if (d.Downloads.TryGetValue(itemId, out var e) && e.State is DownloadState.Paused or DownloadState.Failed) { e.State = DownloadState.Queued; e.Error = null; } });
        Pump();
    }

    public static void Remove(string itemId)
    {
        if (JellyfinApi.ReadOnly) return;
        Cancel(itemId);
        var e = OfflineStore.Get(itemId);
        if (e == null) return;
        foreach (var f in new[] { e.FilePath, e.FilePath + ".part", e.PosterPath, e.BackdropPath }.Concat(e.Subtitles.Select(s => s.Path)))
        {
            try { if (f != null && File.Exists(f)) File.Delete(f); } catch (Exception ex) { Log.Warn("delete " + f + ": " + ex.Message); }
        }
        OfflineStore.Mutate(d =>
        {
            d.Downloads.Remove(itemId);
            // drop series meta when no episode of it is left
            var orphan = d.Series.Keys.Where(sid => !d.Downloads.Values.Any(x => x.Item.SeriesId == sid)).ToList();
            foreach (var sid in orphan) d.Series.Remove(sid);
        });
    }

    public static void Move(string itemId, int delta)
    {
        OfflineStore.Mutate(d =>
        {
            var list = d.Downloads.Values.OrderBy(x => x.Order).ToList();
            var i = list.FindIndex(x => x.ItemId == itemId);
            var j = i + delta;
            if (i < 0 || j < 0 || j >= list.Count) return;
            (list[i], list[j]) = (list[j], list[i]);
            for (var k = 0; k < list.Count; k++) list[k].Order = k;
        });
    }

    private static void Cancel(string itemId)
    {
        lock (Gate)
        {
            if (Running.Remove(itemId, out var c)) c.Cancel();
        }
    }

    // ------------------------------------------------------------ worker

    private static bool _pumping;

    public static void Pump()
    {
        if (Paused || !AppState.IsOnline || AppState.Api == null || JellyfinApi.ReadOnly) return;
        if (AppState.Device.SkipMeteredConnections && Net.IsMetered()) return;
        lock (Gate)
        {
            if (_pumping) return;
            _pumping = true;
        }
        try
        {
            var limitBytes = (long)(AppState.Device.DownloadLimitGb * 1024 * 1024 * 1024);
            var waiting = OfflineStore.AllDownloads()
                .Where(d => d.State == DownloadState.Queued && (d.NotBeforeLocal == null || d.NotBeforeLocal <= DateTime.Now))
                .ToList();
            foreach (var e in waiting)
            {
                lock (Gate)
                {
                    if (Running.Count >= Math.Max(1, AppState.Device.MaxParallelDownloads)) break;
                    if (Running.ContainsKey(e.ItemId)) continue;
                }
                if (limitBytes > 0 && OfflineStore.UsedBytes() + Math.Max(0, e.TotalBytes - e.BytesDone) > limitBytes)
                {
                    OfflineStore.Mutate(d => { e.State = DownloadState.Paused; e.Error = Loc.T("Dl.LimitReached"); });
                    continue;
                }
                var cts = new CancellationTokenSource();
                lock (Gate) Running[e.ItemId] = cts;
                _ = Task.Run(() => RunAsync(e, cts.Token));
            }
        }
        finally
        {
            lock (Gate) _pumping = false;
        }
    }

    private static async Task RunAsync(DownloadEntry e, CancellationToken ct)
    {
        var api = AppState.Api!;
        var part = e.FilePath + ".part";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(e.FilePath)!);
            OfflineStore.Mutate(d => { e.State = DownloadState.Downloading; e.Error = null; });

            var original = e.Quality == "original";
            var path = original ? api.DownloadPath(e.ItemId) : TranscodePath(api, e);
            long have = original && File.Exists(part) ? new FileInfo(part).Length : 0;
            if (!original && File.Exists(part)) File.Delete(part); // transcodes cannot resume

            await using (var input = await api.OpenStreamAsync(path, have, ct))
            {
                if (input.Length > 0) e.TotalBytes = have + input.Length;
                await using var output = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20, true);
                var buf = new byte[1 << 18];
                var sw = Stopwatch.StartNew();
                long windowBytes = 0;
                var lastSave = Stopwatch.StartNew();
                int n;
                while ((n = await input.ReadAsync(buf, ct)) > 0)
                {
                    await output.WriteAsync(buf.AsMemory(0, n), ct);
                    have += n;
                    e.BytesDone = have;
                    windowBytes += n;
                    var limit = AppState.Device.BandwidthLimitKBs;
                    if (limit > 0)
                    {
                        var expectedMs = windowBytes * 1000.0 / (limit * 1024.0);
                        var ahead = expectedMs - sw.Elapsed.TotalMilliseconds;
                        if (ahead > 5) await Task.Delay(TimeSpan.FromMilliseconds(ahead), ct);
                        if (sw.Elapsed.TotalSeconds > 5) { sw.Restart(); windowBytes = 0; }
                    }
                    if (lastSave.ElapsedMilliseconds > 1000)
                    {
                        lastSave.Restart();
                        Progress?.Invoke(e);
                        if (AppState.Device.SkipMeteredConnections && Net.IsMetered())
                            throw new OperationCanceledException("metered");
                    }
                }
            }
            if (e.TotalBytes == 0 || !original) e.TotalBytes = have;
            File.Move(part, e.FilePath, true);

            if (AppState.Prefs.DownloadSubtitles && e.Item.Type is not "Audio" and not "Book") await DownloadSubtitlesAsync(api, e, ct);

            OfflineStore.Mutate(d => { e.State = DownloadState.Done; e.DoneUtc = DateTime.UtcNow; e.BytesDone = e.TotalBytes; });
            Log.Info($"Download done: {e.Item.Name}");
            Completed?.Invoke(e);
        }
        catch (OperationCanceledException)
        {
            OfflineStore.Mutate(d => { if (e.State == DownloadState.Downloading) e.State = DownloadState.Queued; });
        }
        catch (Exception ex)
        {
            Log.Error($"Download {e.Item.Name}", ex);
            OfflineStore.Mutate(d => { e.State = DownloadState.Failed; e.Error = ex.Message; });
        }
        finally
        {
            lock (Gate) Running.Remove(e.ItemId);
            Progress?.Invoke(e);
            Pump();
        }
    }

    private static string TranscodePath(JellyfinApi api, DownloadEntry e)
    {
        var (h, br) = e.Quality switch
        {
            "1080p" => (1080, 8_000_000L),
            "720p" => (720, 4_000_000L),
            _ => (480, 1_500_000L),
        };
        return api.TranscodedDownloadPath(e.ItemId, e.MediaSourceId!, h, br);
    }

    private static async Task DownloadSubtitlesAsync(JellyfinApi api, DownloadEntry e, CancellationToken ct)
    {
        var source = e.Item.MediaSources.FirstOrDefault();
        if (source == null) return;
        // Embedded subtitles are already inside an original file; external ones (and all for transcodes) are fetched separately.
        var subs = source.MediaStreams.Where(s => s.Type == "Subtitle" && (s.IsExternal || e.Quality != "original") && s.IsTextSubtitleStream);
        foreach (var s in subs)
        {
            var fmt = (s.Codec ?? "srt").ToLowerInvariant() is "ass" or "ssa" ? "ass" : "srt";
            var file = Path.ChangeExtension(e.FilePath, $".{s.Index}.{s.Language ?? "und"}.{fmt}");
            try
            {
                await using var input = await api.OpenStreamAsync(api.SubtitleUrl(e.ItemId, source.Id, s.Index, fmt), 0, ct);
                await using var output = File.Create(file);
                await input.CopyToAsync(output, ct);
                e.Subtitles.Add(new DownloadedSubtitle { Index = s.Index, Language = s.Language, Title = s.DisplayTitle, Format = fmt, Path = file, IsDefault = s.IsDefault, IsForced = s.IsForced });
            }
            catch (Exception ex) { Log.Warn($"subtitle {s.Index}: {ex.Message}"); }
        }
    }

    // ------------------------------------------------------------ auto download of next episodes

    /// <summary>Keeps the next N unwatched episodes of series with downloads on disk.</summary>
    public static async Task AutoDownloadNextAsync()
    {
        if (JellyfinApi.ReadOnly) return;
        var n = AppState.Prefs.AutoDownloadNext;
        var api = AppState.Api;
        if (n <= 0 || api == null || !AppState.IsOnline) return;
        var seriesIds = OfflineStore.AllDownloads().Where(d => d.Item.SeriesId != null).Select(d => d.Item.SeriesId!).Distinct().ToList();
        foreach (var sid in seriesIds)
        {
            try
            {
                var eps = await api.GetEpisodesAsync(sid);
                var next = eps.Where(x => x.UserData?.Played != true).Take(n);
                foreach (var ep in next)
                    if (OfflineStore.Get(ep.Id) == null) await EnqueueAsync(ep);
            }
            catch (Exception ex) { Log.Warn("auto download: " + ex.Message); }
        }
    }

    // ------------------------------------------------------------ helpers

    private static string TargetFolder(BaseItem item)
    {
        var root = AppState.Device.DownloadFolder;
        var server = Sanitize(AppState.Server?.Name ?? "Jellyfin");
        if (item.Type == "Audio")
            return Paths.Ensure(Path.Combine(root, server, "Musik", Sanitize(item.AlbumArtist ?? item.Artists?.FirstOrDefault() ?? "Unbekannt"), Sanitize(item.Album ?? "Album")));
        if (item.Type == "Book")
            return Paths.Ensure(Path.Combine(root, server, "Buecher", Sanitize(item.People.FirstOrDefault(p => p.Type is "Author" or "Writer")?.Name ?? item.AlbumArtist ?? "Unbekannt")));
        if (item.IsEpisode)
            return Paths.Ensure(Path.Combine(root, server, "Serien", Sanitize(item.SeriesName ?? "Serie"), Sanitize(item.SeasonName ?? $"Staffel {item.ParentIndexNumber}")));
        return Paths.Ensure(Path.Combine(root, server, "Filme", Sanitize(item.Name + (item.ProductionYear is int y ? $" ({y})" : ""))));
    }

    private static string FileTitle(BaseItem i) => i.Type == "Audio" ? $"{i.IndexNumber ?? 0:00} {i.Name}" : i.IsEpisode
        ? $"{i.SeriesName} S{i.ParentIndexNumber:00}E{i.IndexNumber:00} {i.Name}"
        : i.Name + (i.ProductionYear is int y ? $" ({y})" : "");

    public static string Sanitize(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        s = s.Trim().TrimEnd('.');
        return s.Length > 120 ? s[..120] : s;
    }

    private static async Task<string?> SaveImageAsync(string? url, string file)
    {
        if (url == null) return null;
        try
        {
            file = Path.GetFullPath(file);
            if (File.Exists(file)) return file;
            var bytes = await ImageHttp.GetByteArrayAsync(url);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file, bytes);
            return file;
        }
        catch (Exception ex)
        {
            Log.Warn("image " + ex.Message);
            return null;
        }
    }
}

public static class Net
{
    public static bool IsMetered()
    {
        try
        {
            var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            if (profile == null) return false;
            var cost = profile.GetConnectionCost();
            return cost.NetworkCostType is Windows.Networking.Connectivity.NetworkCostType.Fixed or Windows.Networking.Connectivity.NetworkCostType.Variable
                   || cost.Roaming || cost.OverDataLimit;
        }
        catch
        {
            return false;
        }
    }
}
