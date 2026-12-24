using System.Text;
using Flimmer.Player;

namespace Flimmer.Core;

/// <summary>
/// Headless checks against a (test) server, started with "Flimmer.exe --selftest &lt;phase&gt;" and FLIMMER_HOME set.
/// Phases: online (login, browse, stream, download), offline (server gone: local play + progress), sync (server back).
/// Credentials come from FLIMMER_TEST_SERVER / FLIMMER_TEST_USER / FLIMMER_TEST_PASS. Results: %FLIMMER_HOME%\selftest-&lt;phase&gt;.txt
/// </summary>
public static class SelfTest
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
                default: Check("phase", false, phase); break;
            }
        }
        catch (Exception ex)
        {
            Check("exception", false, ex.GetType().Name + ": " + ex.Message);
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

        // settings sync through the plugin
        AppState.Prefs.StartDelaySeconds = 7;
        AppState.SavePrefs();
        await Task.Delay(1500);
        var remote = await AppState.Api.GetFlimmerUserSettingsAsync();
        Check("prefs synced to plugin", remote.Contains("\"startDelaySeconds\": 7") || remote.Contains("\"StartDelaySeconds\":7") || remote.Contains("\"startDelaySeconds\":7"), remote.Length + " chars");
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
        var movie = OfflineStore.AllDownloads().First(d => !d.Item.IsEpisode).Item;

        var entry = await PlayerLauncher.ResolveAsync(ep1);
        Check("resolves to local file", entry.IsLocal && File.Exists(entry.Url), Path.GetFileName(entry.Url));
        var probe = await MpvProbeAsync(entry.Url);
        Check("mpv plays local file offline", probe.duration > 5, $"duration {probe.duration:0.0} s, {probe.subs} subs");

        try { await PlayerLauncher.ResolveAsync(new BaseItem { Id = "00000000000000000000000000000000", Name = "x" }); Check("not downloaded → error", false); }
        catch (ApiException) { Check("not downloaded → error", true); }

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
        var movie = OfflineStore.AllDownloads().First(d => !d.Item.IsEpisode).Item;
        var ud = await AppState.Api!.GetUserDataAsync(ep1.Id);
        Check("episode progress on server", Math.Abs(ud.PlaybackPositionTicks - 12 * TimeSpan.TicksPerSecond) < TimeSpan.TicksPerSecond, TimeSpan.FromTicks(ud.PlaybackPositionTicks).ToString());
        var md = await AppState.Api.GetUserDataAsync(movie.Id);
        Check("movie watched on server", md.Played);
        Check("movie favourite on server", md.IsFavorite);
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
