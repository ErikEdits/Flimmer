using System.Text;
using Flimmer.Player;
using Flimmer.Views;

namespace Flimmer.Core;

/// <summary>
/// Headless checks against a (test) server, started with "Flimmer.exe --selftest &lt;phase&gt;" and FLIMMER_HOME set.
/// Phases: online (login, browse, stream, download), offline (server gone: local play + progress), sync (server back).
/// Credentials come from FLIMMER_TEST_SERVER / FLIMMER_TEST_USER / FLIMMER_TEST_PASS. Results: %FLIMMER_HOME%\selftest-&lt;phase&gt;.txt
/// </summary>
public static partial class SelfTest
{
    private static readonly StringBuilder Out = new();
    private static int _fails;

    private static void Check(string name, bool ok, string? detail = null)
    {
        Out.AppendLine($"{(ok ? "OK  " : "FAIL")} {name}{(detail != null ? " – " + detail : "")}");
        if (!ok) _fails++;
    }

    public static async Task<int> RunAsync(string phase)
    {
        try
        {
            switch (phase)
            {
                case "online": await OnlineAsync(); break;
                case "offline": await OfflineAsync(); break;
                case "sync": await SyncAsync(); break;
                case "plugins": await PluginsAsync(); break;
                case "plugins2": await Plugins2Async(); break;
                case "plugins-crash": await PluginsCrashAsync(); break;
                case "plugins-safe": await PluginsSafeAsync(); break;
                case "plugins-crash-start": PluginsPage.InstallFile(Path.Combine(Environment.GetEnvironmentVariable("FLIMMER_TEST_PLUGINS") ?? "", "flimmer.test.absturz_1.0.0.flimmer-plugin"), ask: false); break;
                case "pdf": var r = await Views.BookReader.ProbePagesAsync(Environment.GetEnvironmentVariable("FLIMMER_TESTFILE")!); Check("pages", r.pages > 0, r.pages.ToString()); break;
                default: Check("phase", false, phase); break;
            }
        }
        catch (Exception ex)
        {
            var msg = ex.GetType().Name + ": " + ex.Message;
            for (var inner = ex.InnerException; inner != null; inner = inner.InnerException) msg += " → " + inner.GetType().Name + ": " + inner.Message;
            Check("exception", false, msg);
            Log.Error("selftest", ex);
        }
        DownloadManager.Stop();
        Out.AppendLine(_fails == 0 ? "ALL OK" : $"{_fails} FAILED");
        File.WriteAllText(Path.Combine(Paths.Root, $"selftest-{phase}.txt"), Out.ToString(), Encoding.UTF8);
        return _fails == 0 ? 0 : 1;
    }

    private static async Task<BaseItem> FindAsync(string type, string name)
    {
        var res = await AppState.Api!.GetItemsAsync($"recursive=true&includeItemTypes={type}&searchTerm={Uri.EscapeDataString(name)}&fields=MediaSources,Chapters,Path");
        return res.Items.First();
    }

    private static async Task<(BaseItem ep1, BaseItem movie)> TitlesAsync()
    {
        var series = await FindAsync("Series", "One Piece");
        var eps = await AppState.Api!.GetEpisodesAsync(series.Id);
        var ep1 = eps.First(e => e.ParentIndexNumber == 1 && e.IndexNumber == 1);
        var movie = await FindAsync("Movie", "Suzume");
        return (ep1, movie);
    }

    // ------------------------------------------------------------ phase 1

    private static async Task OnlineAsync()
    {
        var address = Environment.GetEnvironmentVariable("FLIMMER_TEST_SERVER") ?? "http://127.0.0.1:8198";
        var api = new JellyfinApi(address, AppState.Device.DeviceId, false);
        var info = await api.GetPublicInfoAsync();
        Check("server reachable", info.Id != null, info.ServerName + " " + info.Version);
        Check("quick connect state readable", true, (await api.QuickConnectEnabledAsync()) ? "enabled" : "disabled");

        try
        {
            await api.AuthenticateAsync(Environment.GetEnvironmentVariable("FLIMMER_TEST_USER")!, "wrong-password-" + Guid.NewGuid());
            Check("wrong password rejected", false);
        }
        catch (ApiException ex) { Check("wrong password rejected", true, ex.Message); }

        var auth = await api.AuthenticateAsync(Environment.GetEnvironmentVariable("FLIMMER_TEST_USER")!, Environment.GetEnvironmentVariable("FLIMMER_TEST_PASS")!);
        Check("login", auth.AccessToken.Length > 0);
        var server = AppState.RememberServer(info, address, false);
        var user = AppState.RememberUser(server, auth);
        api.Token = auth.AccessToken;
        api.UserId = auth.User.Id;
        await AppState.ActivateAsync(server, user, api);
        Check("online after login", AppState.IsOnline);
        Check("token stored encrypted", !File.ReadAllText(Path.Combine(Paths.Root, "servers.json")).Contains(auth.AccessToken));
        Check("plugin detected", AppState.Plugin != null, AppState.Plugin?.Version);
        OfflineStore.Load(server.Id, user.Id);

        var views = await AppState.Api!.GetViewsAsync();
        Check("libraries", views.Count >= 2, string.Join(", ", views.Select(v => v.Name)));
        var (ep1, movie) = await TitlesAsync();
        Check("episode found", ep1.Id.Length > 0, $"{ep1.SeriesName} {ep1.EpisodeLabel}");
        Check("chapters", ep1.Chapters.Count > 0, ep1.Chapters.Count.ToString());
        var seasons = await AppState.Api.GetSeasonsAsync(ep1.SeriesId!);
        Check("seasons", seasons.Count == 2);
        var nextUp = await AppState.Api.GetNextUpAsync();
        Check("next up call", true, nextUp.Count + " items");
        var search = await AppState.Api.SearchAsync("Suz");
        Check("search", search.Any(s => s.Name.StartsWith("Suzume")));

        // server state clean for the progress test
        await AppState.Api.MarkUnplayedAsync(ep1.Id);
        await AppState.Api.UpdateUserDataAsync(ep1.Id, 0, false, DateTime.UtcNow.AddDays(-1));

        // streaming URL + mpv can open it
        var entry = await PlayerLauncher.ResolveAsync(ep1);
        Check("stream url", entry.Url.StartsWith("http") && !entry.IsLocal, entry.IsTranscode ? "transcode" : "direct");
        Check("external/embedded subs listed", entry.Source?.MediaStreams.Any(s => s.Type == "Subtitle") == true);
        var dur = (await MpvProbeAsync(entry.Url)).duration;
        Check("mpv plays stream", dur > 5, $"duration {dur:0.0} s");
        await ParallelStreamAsync(entry);

        // progress report like the player does
        await AppState.Api.ReportStartAsync(new { ItemId = ep1.Id, MediaSourceId = entry.MediaSourceId, PlaySessionId = entry.PlaySessionId, PositionTicks = 0L, CanSeek = true, PlayMethod = "DirectPlay" });
        await AppState.Api.ReportProgressAsync(new { ItemId = ep1.Id, MediaSourceId = entry.MediaSourceId, PlaySessionId = entry.PlaySessionId, PositionTicks = 50_000_000L, IsPaused = false, EventName = "timeupdate" });
        await AppState.Api.ReportStoppedAsync(new { ItemId = ep1.Id, MediaSourceId = entry.MediaSourceId, PlaySessionId = entry.PlaySessionId, PositionTicks = 0L });
        Check("progress reports accepted", true);

        // downloads
        DownloadManager.Start();
        await DownloadManager.EnqueueAsync(ep1);
        await DownloadManager.EnqueueAsync(movie);
        var ep2 = (await AppState.Api.GetEpisodesAsync(ep1.SeriesId!)).First(e => e.ParentIndexNumber == 1 && e.IndexNumber == 2);
        await DownloadManager.EnqueueAsync(ep2, "720p");
        var until = DateTime.UtcNow.AddMinutes(3);
        while (DateTime.UtcNow < until && OfflineStore.AllDownloads().Any(d => d.State is DownloadState.Queued or DownloadState.Downloading))
            await Task.Delay(500);
        foreach (var d in OfflineStore.AllDownloads())
        {
            Check($"download {d.Item.Name}", d.FileAvailable, d.State + " " + (d.Error ?? "") + $" {d.BytesDone / 1024} KB");
            if (d.FileAvailable) Check($"  size matches {d.Item.Name}", d.TotalBytes == 0 || new FileInfo(d.FilePath).Length == d.TotalBytes);
            if (d.Quality == "original")
            {
                var probe = await MpvProbeAsync(d.FilePath);
                Check($"  embedded tracks {d.Item.Name}", probe.subs >= 2 && probe.audio >= 2, $"{probe.audio} audio, {probe.subs} subs");
            }
            else
            {
                Check($"  external subtitles {d.Item.Name}", d.Subtitles.Count >= 2 && d.Subtitles.All(s => File.Exists(s.Path)), d.Subtitles.Count + " files");
                var probe = await MpvProbeAsync(d.FilePath);
                Check($"  transcoded file plays {d.Item.Name}", probe.duration > 5, $"{probe.duration:0.0} s");
            }
            Check($"  poster {d.Item.Name}", d.PosterPath != null && File.Exists(d.PosterPath));
        }
        Check("series meta stored", OfflineStore.Data.Series.ContainsKey(ep1.SeriesId!));
        Check("folder layout", OfflineStore.Get(ep1.Id)?.FilePath.Contains(Path.Combine("Serien", "One Piece")) == true, OfflineStore.Get(ep1.Id)?.FilePath);

        await MusicOnlineAsync();
        await Step("photos", PhotosOnlineAsync);
        await Step("books", BooksOnlineAsync);
        await Step("live TV", LiveTvOnlineAsync);
        await Step("podcasts", PodcastsOnlineAsync);
        await Step("syncplay", SyncPlayOnlineAsync);
        await Step("cast", CastOnlineAsync);

        // settings sync through the plugin
        AppState.Prefs.StartDelaySeconds = 7;
        AppState.SavePrefs();
        await Task.Delay(1500);
        var remote = await AppState.Api.GetFlimmerUserSettingsAsync();
        Check("prefs synced to plugin", remote.Contains("\"startDelaySeconds\": 7") || remote.Contains("\"StartDelaySeconds\":7") || remote.Contains("\"startDelaySeconds\":7"), remote.Length + " chars");
    }

    /// <summary>Runs one test part; a crash there fails only that part.</summary>
    private static async Task Step(string name, Func<Task> part)
    {
        if ((Environment.GetEnvironmentVariable("FLIMMER_SELFTEST_SKIP") ?? "").Split(',').Contains(name)) { Out.AppendLine("SKIP " + name); return; }
        try { await part(); }
        catch (Exception ex) { Check(name + ": no crash", false, ex.GetType().Name + ": " + ex.Message); }
    }

    private static async Task<bool> WaitFor(Func<Task<bool>> cond, double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            if (await cond()) return true;
            await Task.Delay(300);
        }
        return false;
    }

    private static async Task<bool> WaitFor(Func<bool> cond, double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            if (cond()) return true;
            await Task.Delay(100);
        }
        return cond();
    }

    private static string Names() => string.Join(" | ", MusicPlayer.Queue.Select((q, i) => (i == MusicPlayer.Index ? "*" : "") + q.Name));

    private static async Task MusicOnlineAsync()
    {
        var api = AppState.Api!;
        var lib = (await api.GetViewsAsync()).FirstOrDefault(v => v.CollectionType == "music");
        Check("music library", lib != null);
        if (lib == null) return;
        var albums = await api.GetMusicAsync(lib.Id, "MusicAlbum");
        Check("music: albums", albums.Count == 2, string.Join(", ", albums.Select(a => a.Name)));
        var artists = await api.GetMusicArtistsAsync(lib.Id);
        Check("music: artists", artists.Count == 2, string.Join(", ", artists.Select(a => a.Name)));
        var neon = albums.First(a => a.Name == "Neonregen");
        var spring = albums.First(a => a.Name == "Frühlingsluft");
        var tracks = await api.GetAlbumTracksAsync(neon.Id);
        var ft = await api.GetAlbumTracksAsync(spring.Id);
        Check("music: album tracks in order", tracks.Select(t => t.IndexNumber).SequenceEqual(new int?[] { 1, 2, 3, 4 }), string.Join(", ", tracks.Select(t => t.Name)));
        var lyr = await api.GetLyricsAsync(tracks[0].Id);
        Check("music: synced lyrics from server", lyr.Lyrics.Count >= 5 && lyr.Lyrics.All(l => l.Start != null), lyr.Lyrics.Count + " lines");
        var mix = await api.GetInstantMixAsync(tracks[0].Id);
        Check("music: instant mix (radio)", mix.Count > 0, mix.Count + " songs");
        foreach (var t in tracks.Concat(ft)) await api.MarkUnplayedAsync(t.Id);

        AppState.Prefs.MusicVolume = 0; // silent: the test must not be heard
        await MusicPlayer.PlayAsync(tracks);
        Check("music: starts", await WaitFor(() => MusicPlayer.Index == 0 && MusicPlayer.Position > 0.5, 20), Names());
        Check("music: lyrics loaded", await WaitFor(() => MusicPlayer.Lyrics.Count >= 5, 5), MusicPlayer.Lyrics.Count + " lines");
        MusicPlayer.Seek(6.5);
        await WaitFor(() => MusicPlayer.Position > 6.6, 5);
        Check("music: lyric line follows position", MusicPlayer.LyricIndex() == 1, $"line {MusicPlayer.LyricIndex()} at {MusicPlayer.Position:0.0} s");
        MusicPlayer.Next();
        Check("music: next song", await WaitFor(() => MusicPlayer.Index == 1 && MusicPlayer.Position > 0.3, 10), Names());
        MusicPlayer.Seek(MusicPlayer.Duration - 1.5);
        Check("music: plays on into song 3 (gapless)", await WaitFor(() => MusicPlayer.Index == 2 && MusicPlayer.Position > 0.2, 10), Names());

        MusicPlayer.PlayNext(new[] { ft[0] });
        Check("music: play next inserts after current", MusicPlayer.Queue[MusicPlayer.Index + 1].Id == ft[0].Id, Names());
        MusicPlayer.AddToQueue(new[] { ft[1] });
        Check("music: add to queue appends", MusicPlayer.Queue[^1].Id == ft[1].Id, Names());
        var count = MusicPlayer.Queue.Count;
        MusicPlayer.Move(MusicPlayer.Queue.Count - 1, MusicPlayer.Index + 1);
        Check("music: move", MusicPlayer.Queue[MusicPlayer.Index + 1].Id == ft[1].Id, Names());
        MusicPlayer.Remove(MusicPlayer.Index + 1);
        Check("music: remove", MusicPlayer.Queue.Count == count - 1 && MusicPlayer.Queue[MusicPlayer.Index + 1].Id == ft[0].Id, Names());
        MusicPlayer.Next();
        Check("music: mpv playlist matches the queue after edits",
            await WaitFor(() => MusicPlayer.Current?.Id == ft[0].Id && MusicPlayer.MpvGet("path")?.Contains(ft[0].Id) == true, 10),
            $"{MusicPlayer.Current?.Name} / {MusicPlayer.MpvGet("path")}");

        var before = MusicPlayer.Queue.Select(q => q.Id).OrderBy(x => x).ToList();
        var cur = MusicPlayer.Current?.Id;
        MusicPlayer.ToggleShuffle();
        Check("music: shuffle keeps all songs and the current one", MusicPlayer.Shuffle && MusicPlayer.Current?.Id == cur && MusicPlayer.Queue.Select(q => q.Id).OrderBy(x => x).SequenceEqual(before));
        MusicPlayer.ToggleShuffle();
        Check("music: shuffle off", !MusicPlayer.Shuffle && MusicPlayer.Queue.Count == before.Count);
        MusicPlayer.CycleRepeat();
        Check("music: repeat all", MusicPlayer.Repeat == RepeatMode.All && MusicPlayer.MpvGet("loop-playlist") == "inf");
        MusicPlayer.CycleRepeat();
        Check("music: repeat one", MusicPlayer.Repeat == RepeatMode.One && MusicPlayer.MpvGet("loop-file") == "inf");
        MusicPlayer.CycleRepeat();

        AppState.Prefs.EqEnabled = true;
        AppState.Prefs.EqBands = (double[])MusicPlayer.EqPresets[1].bands.Clone();
        MusicPlayer.ApplyEqualizer();
        var p0 = MusicPlayer.Position;
        await Task.Delay(1200);
        var af = MusicPlayer.MpvGet("af") ?? "";
        Check("music: equalizer filter active", af.Contains("equalizer") && MusicPlayer.Position > p0 + 0.5, af.Length > 90 ? af[..90] + "…" : af);
        AppState.Prefs.EqEnabled = false;
        MusicPlayer.ApplyEqualizer();
        Check("music: equalizer off", string.IsNullOrEmpty(MusicPlayer.MpvGet("af")) || MusicPlayer.MpvGet("af") == "[]");

        MusicPlayer.SetPaused(true);
        Check("music: pause", await WaitFor(() => MusicPlayer.Paused, 3));
        MusicPlayer.Stop();
        Check("music: stop clears", !MusicPlayer.IsActive && MusicPlayer.Queue.Count == 0);
        await Task.Delay(2000);
        var ud = await api.GetUserDataAsync(tracks[1].Id);
        Check("music: song heard to the end counts on server", ud.Played || ud.PlayCount > 0, $"played {ud.Played}, count {ud.PlayCount}");

        // downloads: one album + one song with lyrics
        await DownloadManager.EnqueueManyAsync(ft, "original");
        await DownloadManager.EnqueueAsync(tracks[0], "720p"); // songs ignore the quality
        await WaitFor(() => !OfflineStore.AllDownloads().Any(d => d.State is DownloadState.Queued or DownloadState.Downloading), 120);
        foreach (var t in ft.Append(tracks[0]))
        {
            var d = OfflineStore.Get(t.Id);
            Check($"music download {t.Name}", d is { FileAvailable: true, Quality: "original" } && Path.GetExtension(d.FilePath) is ".mp3" or ".flac", d?.FilePath);
        }
        var d1 = OfflineStore.Get(ft[0].Id);
        Check("music: folder layout", d1?.FilePath.Contains(Path.Combine("Musik", "Kirschblüten-Orchester", "Frühlingsluft")) == true, d1?.FilePath);
        Check("music: album cover stored", OfflineStore.Data.Albums.TryGetValue(spring.Id, out var al) && al.PosterPath != null && File.Exists(al.PosterPath));
        var lyricsFile = OfflineStore.Get(tracks[0].Id) is { } d0 ? Path.ChangeExtension(d0.FilePath, ".lyrics.json") : "";
        Check("music: lyrics stored with download", File.Exists(lyricsFile), Path.GetFileName(lyricsFile));
    }

    private static async Task MusicOfflineAsync()
    {
        var albums = Views.MusicUi.OfflineAlbums();
        Check("music offline: albums from downloads", albums.Count == 2, string.Join(", ", albums.Select(a => a.Name)));
        var spring = albums.FirstOrDefault(a => a.Name == "Frühlingsluft");
        if (spring == null) return;
        var tracks = await MusicPlayer.TracksOfAsync(spring);
        Check("music offline: album songs", tracks.Count == 3 && tracks[0].IndexNumber == 1, string.Join(", ", tracks.Select(t => t.Name)));
        AppState.Prefs.MusicVolume = 0;
        await MusicPlayer.PlayAsync(tracks);
        Check("music offline: plays local file", await WaitFor(() => MusicPlayer.Position > 0.5, 15) && File.Exists(MusicPlayer.MpvGet("path") ?? ""), MusicPlayer.MpvGet("path"));
        MusicPlayer.Seek(MusicPlayer.Duration - 1.2);
        Check("music offline: next song", await WaitFor(() => MusicPlayer.Index == 1, 10), Names());
        await Task.Delay(500);
        Check("music offline: heard song waits for sync", OfflineStore.Data.Progress.TryGetValue(tracks[0].Id, out var pr) && pr.Played && pr.Dirty);
        var song = OfflineStore.AllDownloads().First(d => d.Item.Type == "Audio" && d.Item.HasLyrics == true).Item;
        await MusicPlayer.PlayAsync(new[] { song });
        Check("music offline: lyrics from the download", await WaitFor(() => MusicPlayer.Lyrics.Count >= 5, 8), MusicPlayer.Lyrics.Count + " lines");
        MusicPlayer.Stop();
    }

    // ------------------------------------------------------------ phase 2 (test server stopped)

    private static async Task OfflineAsync()
    {
        var server = AppState.Store.Find(AppState.Device.LastServerId!)!;
        var user = server.Users.First(u => u.Id == AppState.Device.LastUserId);
        var conn = await AppState.ConnectAsync(server);
        Check("server unreachable", conn == null);
        await AppState.ActivateAsync(server, user, conn?.api);
        Check("offline mode", !AppState.IsOnline);
        OfflineStore.Load(server.Id, user.Id);
        var ep1 = OfflineStore.AllDownloads().First(d => d.Item.IsEpisode && d.Item.IndexNumber == 1).Item;
        var movie = OfflineStore.AllDownloads().First(d => d.Item.Type == "Movie").Item;

        var entry = await PlayerLauncher.ResolveAsync(ep1);
        Check("resolves to local file", entry.IsLocal && File.Exists(entry.Url), Path.GetFileName(entry.Url));
        var probe = await MpvProbeAsync(entry.Url);
        Check("mpv plays local file offline", probe.duration > 5, $"duration {probe.duration:0.0} s, {probe.subs} subs");

        try { await PlayerLauncher.ResolveAsync(new BaseItem { Id = "00000000000000000000000000000000", Name = "x" }); Check("not downloaded → error", false); }
        catch (ApiException) { Check("not downloaded → error", true); }

        await MusicOfflineAsync();
        await Step("books offline", BooksOfflineAsync);
        await Step("podcasts offline", PodcastsOfflineAsync);

        // what the player stores when stopping offline
        var pos = 12 * TimeSpan.TicksPerSecond;
        OfflineStore.RecordProgress(ep1.Id, pos, false, dirty: true);
        OfflineStore.AddSession(new OfflineSession { ItemId = ep1.Id, StartedUtc = DateTime.UtcNow.AddSeconds(-12), EndedUtc = DateTime.UtcNow, WatchedTicks = pos, PositionTicks = pos });
        OfflineStore.RecordProgress(movie.Id, 0, true, dirty: true);
        await Views.ItemActions.ToggleFavoriteAsync(movie);
        OfflineStore.Save();
        Check("pending changes", OfflineStore.PendingCount >= 3, OfflineStore.PendingCount.ToString());
        var overlay = new BaseItem { Id = ep1.Id, UserData = new UserItemData() };
        OfflineStore.Overlay(overlay);
        Check("offline overlay shows progress", overlay.UserData!.PlaybackPositionTicks == pos);
    }

    // ------------------------------------------------------------ phase 3 (server back)

    private static async Task SyncAsync()
    {
        var server = AppState.Store.Find(AppState.Device.LastServerId!)!;
        var user = server.Users.First(u => u.Id == AppState.Device.LastUserId);
        OfflineStore.Load(server.Id, user.Id);
        var before = OfflineStore.PendingCount;
        var conn = await AppState.ConnectAsync(server);
        Check("server reachable again", conn != null);
        await AppState.ActivateAsync(server, user, conn?.api);
        Check("online", AppState.IsOnline);
        AppState.Device.ConflictMode = "furthest";
        await SyncService.SyncAsync();
        Check("nothing pending after sync", OfflineStore.PendingCount == 0, $"{before} → {OfflineStore.PendingCount}");

        var ep1 = OfflineStore.AllDownloads().First(d => d.Item.IsEpisode && d.Item.IndexNumber == 1).Item;
        var movie = OfflineStore.AllDownloads().First(d => d.Item.Type == "Movie").Item;
        var ud = await AppState.Api!.GetUserDataAsync(ep1.Id);
        Check("episode progress on server", Math.Abs(ud.PlaybackPositionTicks - 12 * TimeSpan.TicksPerSecond) < TimeSpan.TicksPerSecond, TimeSpan.FromTicks(ud.PlaybackPositionTicks).ToString());
        var md = await AppState.Api.GetUserDataAsync(movie.Id);
        Check("movie watched on server", md.Played);
        Check("movie favourite on server", md.IsFavorite);
        var song = OfflineStore.AllDownloads().FirstOrDefault(d => d.Item.Type == "Audio" && d.Item.Album == "Frühlingsluft" && d.Item.IndexNumber == 1)?.Item;
        if (song != null)
        {
            var sd = await AppState.Api.GetUserDataAsync(song.Id);
            Check("song heard offline counts on server", sd.Played || sd.PlayCount > 0, $"played {sd.Played}, count {sd.PlayCount}");
        }
        await Step("books sync", BooksSyncAsync);
        foreach (var l in OfflineStore.Data.SyncLog.TakeLast(6)) Out.AppendLine("     log: " + l.Text);

        if (AppState.HasPlugin("stats"))
        {
            var stats = await AppState.Api.GetStatsAsync();
            Check("offline session in plugin stats", stats.OfflineHours > 0, $"{stats.OfflineHours * 3600:0} s");
        }

        // conflict: server got newer progress meanwhile (another device) → furthest wins
        OfflineStore.RecordProgress(ep1.Id, 20 * TimeSpan.TicksPerSecond, false, dirty: true);
        await Task.Delay(1200);
        await AppState.Api.UpdateUserDataAsync(ep1.Id, 25 * TimeSpan.TicksPerSecond + 40 * TimeSpan.TicksPerSecond, false, DateTime.UtcNow);
        await SyncService.SyncAsync();
        ud = await AppState.Api.GetUserDataAsync(ep1.Id);
        Check("conflict: further server progress kept", ud.PlaybackPositionTicks == 65 * TimeSpan.TicksPerSecond, TimeSpan.FromTicks(ud.PlaybackPositionTicks).ToString());

        // clean up the test user's state
        await AppState.Api.MarkUnplayedAsync(movie.Id);
        await AppState.Api.SetFavoriteAsync(movie.Id, false);
        await AppState.Api.UpdateUserDataAsync(ep1.Id, 0, false, DateTime.UtcNow);
    }

    // ------------------------------------------------------------ mpv without a window

    private static async Task<(double duration, int audio, int subs)> MpvProbeAsync(string url)
    {
        if (!Mpv.IsAvailable()) return (-1, 0, 0);
        using var m = new Mpv();
        m.SetOption("vo", "null");
        m.SetOption("ao", "null");
        m.SetOption("pause", "yes");
        m.SetOption("idle", "yes");
        m.SetOption("terminal", "no");
        var loaded = new TaskCompletionSource<bool>();
        m.Event += (id, reason) =>
        {
            if (id == Mpv.EventId.FileLoaded) loaded.TrySetResult(true);
            if (id == Mpv.EventId.EndFile && reason == 4) loaded.TrySetResult(false);
        };
        m.Initialize();
        m.Command("loadfile", url, "replace");
        var done = await Task.WhenAny(loaded.Task, Task.Delay(20_000));
        if (done != loaded.Task || !loaded.Task.Result) return (0, 0, 0);
        int audio = 0, subs = 0;
        var n = (int)m.GetDouble("track-list/count");
        for (var i = 0; i < n; i++)
        {
            var t = m.Get($"track-list/{i}/type");
            if (t == "audio") audio++;
            if (t == "sub") subs++;
        }
        return (m.GetDouble("duration"), audio, subs);
    }
}
