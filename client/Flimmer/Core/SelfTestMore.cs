using System.IO;
using System.Text.Json.Nodes;
using Flimmer.Player;
using Flimmer.Views;

namespace Flimmer.Core;

/// <summary>Self test parts for photos, books and live TV (no window, no sound).</summary>
public static partial class SelfTest
{
    private static bool Skip(string name) => (Environment.GetEnvironmentVariable("FLIMMER_SELFTEST_SKIP") ?? "").Split(',').Contains(name);

    private static async Task<BaseItem?> ViewAsync(string collectionType) =>
        (await AppState.Api!.GetViewsAsync()).FirstOrDefault(v => v.CollectionType == collectionType);

    private static async Task PhotosOnlineAsync()
    {
        var api = AppState.Api!;
        var view = await ViewAsync("homevideos");
        Check("photos: library found", view != null);
        if (view == null) return;
        var all = (await api.GetAsync<ItemsResult>($"/Items?userId={api.UserId}&parentId={view.Id}&recursive=true&includeItemTypes=Photo&fields=Width,Height,ParentId,Path")).Items;
        var albums = (await api.GetAsync<ItemsResult>($"/Items?userId={api.UserId}&parentId={view.Id}&recursive=true&includeItemTypes=PhotoAlbum")).Items;
        Check("photos: 9 photos in 2 folders", all.Count == 9 && albums.Count == 2, $"{all.Count} photos, {albums.Count} folders");
        var p = all.First(x => x.Name.Contains("Leuchtturm"));
        Check("photos: size known", p.Width == 1600 && p.Height == 1067, $"{p.Width}x{p.Height}");
        var tag = p.ImageTags.GetValueOrDefault("Primary");
        var big = await ImageCache.GetAsync(api.ImageUrl(p.Id, "Primary", tag, null, 1600));
        Check("photos: big image loads", big is { PixelWidth: >= 1200 }, big?.PixelWidth.ToString());
        var found = await api.SearchAsync("Leuchtturm");
        Check("photos: search finds photos", found.Any(x => x.Type == "Photo"));
        await using (var s = await api.OpenStreamAsync(api.DownloadPath(p.Id), 0, CancellationToken.None))
        {
            var buf = new byte[3];
            var n = await s.ReadAsync(buf);
            Check("photos: original download is a JPEG", n == 3 && buf[0] == 0xFF && buf[1] == 0xD8);
        }
    }

    private static async Task<BaseItem> BookAsync(string name)
    {
        var api = AppState.Api!;
        var view = await ViewAsync("books") ?? throw new InvalidOperationException("no books library");
        var books = (await api.GetAsync<ItemsResult>($"/Items?userId={api.UserId}&parentId={view.Id}&recursive=true&includeItemTypes=Book&fields=Path,MediaSources")).Items;
        return books.First(b => b.Name.Contains(name));
    }

    private static async Task BooksOnlineAsync()
    {
        var api = AppState.Api!;
        var epub = await BookAsync("Testbuch");
        var pdf = await BookAsync("Testheft");
        var comic = await BookAsync("Testcomic");
        Check("books: 3 formats on the server", BookReader.FormatName(epub) == "EPUB" && BookReader.FormatName(pdf) == "PDF" && BookReader.FormatName(comic) == Loc.T("Book.Comic"));

        var file = await BookReader.FetchForTestAsync(epub);
        var dir = Path.Combine(Paths.Cache, "selftest-epub");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        System.IO.Compression.ZipFile.ExtractToDirectory(file, dir);
        var e = Epub.Load(dir);
        Check("books: EPUB chapters and contents", e.Spine.Count == 3 && e.IndexOf(e.Spine[1]) == 1, $"{e.Spine.Count} chapters, {e.Toc.Count} toc");

        if (!Skip("books-pdf"))
        {
            var pdfFile = await BookReader.FetchForTestAsync(pdf);
            var pp = await BookReader.ProbePagesAsync(pdfFile);
            Check("books: PDF pages render", pp.pages == 4 && pp.width >= 600, $"{pp.pages} pages, {pp.width} px");
        }
        if (!Skip("books-comic"))
        {
            var comicFile = await BookReader.FetchForTestAsync(comic);
            var cp = await BookReader.ProbePagesAsync(comicFile);
            Check("books: comic pages render", cp.pages == 6 && cp.width >= 400, $"{cp.pages} pages, {cp.width} px");
        }
        if (Skip("books-dl")) return;

        // reading position: page 3 of the PDF, then on the server and back
        await BookReader.SaveProgressAsync(pdf, 2, false);
        var ud = await api.GetUserDataAsync(pdf.Id);
        Check("books: reading position on the server", ud.PlaybackPositionTicks == 2 * TimeSpan.TicksPerSecond && !ud.Played, TimeSpan.FromTicks(ud.PlaybackPositionTicks).ToString());
        var again = await api.GetItemAsync(pdf.Id);
        Check("books: continue at page 3", BookReader.SavedPosition(again) == 2);
        await BookReader.SaveProgressAsync(pdf, 3, true);
        Check("books: last page marks as read", (await api.GetUserDataAsync(pdf.Id)).Played);
        await api.MarkUnplayedAsync(pdf.Id);
        await api.UpdateUserDataAsync(pdf.Id, 0, false, DateTime.UtcNow);

        // download for offline reading
        await DownloadManager.EnqueueAsync(comic, "original");
        await DownloadManager.EnqueueAsync(epub, "original");
        DownloadManager.Pump();
        await WaitFor(() => OfflineStore.Get(comic.Id)?.State == DownloadState.Done && OfflineStore.Get(epub.Id)?.State == DownloadState.Done, 60);
        var dl = OfflineStore.Get(comic.Id);
        Check("books: download done", dl is { FileAvailable: true } && dl.FilePath.EndsWith(".cbz") && dl.FilePath.Contains("Buecher"), dl?.FilePath);
    }

    private static async Task BooksOfflineAsync()
    {
        var comic = OfflineStore.AllDownloads().FirstOrDefault(d => d.Item.Type == "Book" && d.Item.Name.Contains("Testcomic"))?.Item;
        Check("books offline: downloaded comic listed", comic != null);
        if (comic == null) return;
        var file = await BookReader.FetchForTestAsync(comic);
        var cp = await BookReader.ProbePagesAsync(file);
        Check("books offline: reads the downloaded file", cp.pages == 6 && file == OfflineStore.Get(comic.Id)!.FilePath, Path.GetFileName(file));
        await BookReader.SaveProgressAsync(comic, 4, false);
        Check("books offline: position kept for the sync", OfflineStore.Data.Progress.TryGetValue(comic.Id, out var p) && p.Dirty && p.PositionTicks == 4 * TimeSpan.TicksPerSecond);
        try { await BookReader.FetchForTestAsync(new BaseItem { Id = "0000000000000000000000000000000b", Name = "x", Type = "Book", Path = "x.epub" }); Check("books offline: not downloaded → message", false); }
        catch (InvalidOperationException) { Check("books offline: not downloaded → message", true); }
    }

    private static async Task BooksSyncAsync()
    {
        var comic = OfflineStore.AllDownloads().FirstOrDefault(d => d.Item.Type == "Book" && d.Item.Name.Contains("Testcomic"))?.Item;
        if (comic == null) return;
        var ud = await AppState.Api!.GetUserDataAsync(comic.Id);
        Check("books: page read offline is on the server", ud.PlaybackPositionTicks == 4 * TimeSpan.TicksPerSecond, TimeSpan.FromTicks(ud.PlaybackPositionTicks).ToString());
        await AppState.Api.UpdateUserDataAsync(comic.Id, 0, false, DateTime.UtcNow);
    }

    private static async Task LiveTvOnlineAsync()
    {
        var api = AppState.Api!;
        var view = await ViewAsync("livetv");
        Check("live TV: shown as library", view != null);
        if (view == null) return;
        var ch = await LiveTvApi.ChannelsAsync(api);
        Check("live TV: 3 channels with current program", ch.Count == 3 && ch.All(c => c.CurrentProgram != null), string.Join(", ", ch.Select(c => c.Name + ": " + c.CurrentProgram?.Name)));
        var now = DateTime.UtcNow;
        var progs = await LiveTvApi.ProgramsAsync(api, now, now.AddHours(6));
        Check("live TV: guide for the next hours", progs.Count >= 18, progs.Count + " programs");

        // record a program that starts later, then cancel it
        var next = progs.First(p => p.StartDate > now.AddMinutes(5));
        await LiveTvApi.RecordAsync(api, next.Id, false);
        var timers = await LiveTvApi.TimersAsync(api);
        var t = timers.FirstOrDefault(x => (string?)x["ProgramId"] == next.Id);
        Check("live TV: recording scheduled", t != null, $"{timers.Count} timers");
        var prog = await api.GetItemAsync(next.Id);
        Check("live TV: program knows its recording", prog.TimerId != null);
        if (t != null) await LiveTvApi.CancelTimerAsync(api, (string)t["Id"]!);
        Check("live TV: recording cancelled", !(await LiveTvApi.TimersAsync(api)).Any(x => (string?)x["ProgramId"] == next.Id));

        // watch a channel (no window, no sound)
        var entry = await PlayerLauncher.ResolveAsync(ch[0]);
        Check("live TV: channel stream resolved", entry.IsLive && !string.IsNullOrEmpty(entry.Url), (entry.IsTranscode ? "transcode" : "direct") + (entry.LiveStreamId != null ? ", live stream id" : ""));
        var probe = await MpvProbeAsync(entry.Url);
        Check("live TV: channel plays", probe.audio >= 1, $"{probe.audio} audio tracks");
        try
        {
            await api.ReportStoppedAsync(new { ItemId = ch[0].Id, MediaSourceId = entry.MediaSourceId, PlaySessionId = entry.PlaySessionId, LiveStreamId = entry.LiveStreamId, PositionTicks = 0 });
            Check("live TV: stream closed", true);
        }
        catch (Exception ex) { Check("live TV: stream closed", false, ex.Message); }
    }

    private const string TestFeed = "http://127.0.0.1:8199/podcast/feed.xml";

    private static async Task PodcastsOnlineAsync()
    {
        AppState.Prefs.MusicVolume = 0; // silent
        foreach (var s in Podcasts.Subscriptions.ToList()) Podcasts.Unsubscribe(s.FeedUrl);
        var feed = await Podcasts.SubscribeAsync(TestFeed);
        Check("podcasts: feed read", feed.Title == "Flimmer Testfunk" && feed.Episodes.Count == 3 && feed.Episodes[0].Title.StartsWith("Folge 3"),
            $"{feed.Title}, {feed.Episodes.Count} episodes, newest: {feed.Episodes.FirstOrDefault()?.Title}");
        Check("podcasts: dates and lengths", feed.Episodes.All(e => e.Published?.Year == 2026 && e.Seconds >= 20), string.Join(", ", feed.Episodes.Select(e => $"{e.Published:dd.MM} {e.Seconds}s")));
        Check("podcasts: subscription stored with the account", Podcasts.IsSubscribed(TestFeed));

        var ep1 = feed.Episodes.Last();
        var item = Podcasts.ToItem(feed, ep1);
        await MusicPlayer.PlayAsync(new[] { item });
        Check("podcasts: episode plays", await WaitFor(() => MusicPlayer.Current?.Id == item.Id && MusicPlayer.Position > 6, 20), $"{MusicPlayer.Position:0.0} s");
        MusicPlayer.Stop();
        var pos = Podcasts.Position(item.Id);
        Check("podcasts: position remembered", pos is { Played: false, Seconds: > 5 and < 16 }, $"{pos?.Seconds:0.0} s");
        await MusicPlayer.PlayAsync(new[] { Podcasts.ToItem(feed, ep1) });
        var resumed = await WaitFor(() => MusicPlayer.Position >= (pos?.Seconds ?? 99) - 1.5, 10);
        Check("podcasts: continues where it stopped", resumed, $"{MusicPlayer.Position:0.0} s");
        MusicPlayer.Seek(Math.Max(0, MusicPlayer.Duration - 1.5));
        Check("podcasts: heard to the end = played", await WaitFor(() => Podcasts.Position(item.Id)?.Played == true, 10));
        MusicPlayer.Stop();

        var ep2 = feed.Episodes[1];
        await Podcasts.DownloadAsync(feed, ep2);
        var local = Podcasts.LocalPath(ep2.Id);
        Check("podcasts: episode downloaded", local != null && local.EndsWith(".mp3") && local.Contains("Podcasts"), local);

        // a "new" episode: pretend only episode 2 was known
        Podcasts.Local.NewestSeen[TestFeed] = ep2.Id;
        string? told = null;
        await Podcasts.CheckNewAsync(force: true, notify: (t, x) => told = $"{t}: {x}");
        Check("podcasts: new episode announced", told?.Contains("Folge 3") == true, told);
        told = null;
        await Podcasts.CheckNewAsync(force: true, notify: (t, x) => told = $"{t}: {x}");
        Check("podcasts: not announced twice", told == null, told);
    }

    private static async Task SyncPlayOnlineAsync()
    {
        var api = AppState.Api!;
        var (_, movie) = await TitlesAsync();
        var target = new FakeSyncTarget();
        SyncPlay.Init();
        SyncPlay.TargetFactory = () => target;
        ServerSocket.Start();
        Check("syncplay: live connection to the server", await WaitFor(() => ServerSocket.Connected, 15));
        await SyncPlay.SyncClockAsync();
        Check("syncplay: server clock known", Math.Abs((SyncPlay.ServerNow - DateTime.UtcNow).TotalSeconds) < 5, $"{(SyncPlay.ServerNow - DateTime.UtcNow).TotalMilliseconds:0} ms");

        await SyncPlay.CreateAsync("Flimmer Test");
        Check("syncplay: group created and joined", await WaitFor(() => SyncPlay.Group?.GroupName == "Flimmer Test", 10), SyncPlay.Group?.GroupName);
        var listed = await SyncPlay.ListAsync();
        Check("syncplay: group listed on the server", listed.Any(g => g.GroupId == SyncPlay.Group?.GroupId), $"{listed.Count} groups");

        await SyncPlay.StartAsync(new[] { movie }, 0, 0);
        Check("syncplay: queue loads the movie in the player", await WaitFor(() => target.ItemId == movie.Id && SyncPlay.PlaylistItemId != null, 15), target.ItemId);
        Check("syncplay: group starts playing (after everyone is ready)", await WaitFor(() => !target.Paused, 15), $"{SyncPlay.LastCommand}, state {SyncPlay.State}");
        await Task.Delay(2000);
        var p1 = target.Position;
        Check("syncplay: player runs", p1 > 1 && p1 < 4, $"{p1:0.0} s");

        await SyncPlay.RequestPauseAsync();
        Check("syncplay: pause reaches the player", await WaitFor(() => target.Paused, 10), SyncPlay.LastCommand);
        var paused = target.Position;
        await SyncPlay.RequestSeekAsync(42);
        Check("syncplay: seek reaches the player", await WaitFor(() => Math.Abs(target.Position - 42) < 0.5, 10), $"{target.Position:0.0} s (was {paused:0.0})");
        await SyncPlay.RequestUnpauseAsync();
        Check("syncplay: play again from 42 s", await WaitFor(() => !target.Paused, 10) && target.Position >= 41.5 && target.Position < 45, $"{target.Position:0.0} s, {SyncPlay.LastCommand}");

        if (SyncPlay.ChatAvailable)
        {
            await SyncPlay.SendChatAsync("Hallo aus dem Test");
            Check("syncplay chat: own message comes back", await WaitFor(() => SyncPlay.Chat.Any(m => m.Text == "Hallo aus dem Test"), 6));
            // a second person (the test admin) joins and writes
            var other = new JellyfinApi(api.BaseUrl, "selftest-second-" + Guid.NewGuid().ToString("N")[..8]);
            var a2 = await other.AuthenticateAsync(Environment.GetEnvironmentVariable("FLIMMER_TEST_ADMIN")!, Environment.GetEnvironmentVariable("FLIMMER_TEST_ADMIN_PASS")!);
            other.Token = a2.AccessToken;
            other.UserId = a2.User!.Id;
            await other.PostAsync("/SyncPlay/Join", new { GroupId = SyncPlay.Group!.GroupId });
            Check("syncplay: second member seen", await WaitFor(() => SyncPlay.Group?.Participants.Count >= 2, 10), string.Join(", ", SyncPlay.Group?.Participants ?? new()));
            await other.PostAsync("/Flimmer/Chat/" + SyncPlay.Group!.GroupId, new { text = "Hallo zurück" });
            Check("syncplay chat: message of the other person arrives", await WaitFor(() => SyncPlay.Chat.Any(m => m.Text == "Hallo zurück" && m.UserId != AppState.User?.Id), 8));
            try { await other.PostAsync("/SyncPlay/Leave"); await other.PostAsync("/Sessions/Logout"); } catch { }
        }
        else Check("syncplay chat: plugin offers chat", false, "plugin feature 'chat' missing");

        var gid = SyncPlay.Group?.GroupId;
        await SyncPlay.LeaveAsync();
        Check("syncplay: group left", !SyncPlay.InGroup && await WaitFor(async () => !(await SyncPlay.ListAsync()).Any(g => g.GroupId == gid), 10));
        ServerSocket.Stop();
    }

    private static async Task PodcastsOfflineAsync()
    {
        AppState.Prefs.MusicVolume = 0;
        var feed = await Podcasts.GetFeedAsync(TestFeed, refresh: false);
        Check("podcasts offline: episodes from the saved copy", feed.Episodes.Count == 3);
        var ep2 = feed.Episodes[1];
        var local = Podcasts.LocalPath(ep2.Id);
        await MusicPlayer.PlayAsync(new[] { Podcasts.ToItem(feed, ep2) });
        Check("podcasts offline: plays the downloaded file", await WaitFor(() => MusicPlayer.Position > 0.5, 15) && local != null && MusicPlayer.MpvGet("path") == local, MusicPlayer.MpvGet("path"));
        MusicPlayer.Stop();
        Podcasts.DeleteDownload(ep2.Id);
        Podcasts.Unsubscribe(TestFeed);
    }
}

/// <summary>Stand-in player for the SyncPlay test: no window, no sound, just a clock.</summary>
internal sealed class FakeSyncTarget : ISyncTarget
{
    private double _base;
    private DateTime? _runningSince;
    public string? ItemId { get; private set; }
    public bool Paused => _runningSince == null;
    public bool Ready => ItemId != null;
    public double Position => _base + (_runningSince is { } t ? (DateTime.UtcNow - t).TotalSeconds : 0);
    public DateTime? UnpausedAt { get; private set; }
    public int Loads { get; private set; }

    public Task LoadAsync(BaseItem item, long startTicks)
    {
        ItemId = item.Id;
        _base = startTicks / (double)TimeSpan.TicksPerSecond;
        _runningSince = null;
        Loads++;
        return Task.CompletedTask;
    }

    public void SetPaused(bool paused)
    {
        if (paused && _runningSince != null) { _base = Position; _runningSince = null; }
        else if (!paused && _runningSince == null) { _runningSince = DateTime.UtcNow; UnpausedAt = DateTime.UtcNow; }
    }

    public void SeekTo(double seconds)
    {
        _base = seconds;
        if (_runningSince != null) _runningSince = DateTime.UtcNow;
    }

    public void Stop() { ItemId = null; _runningSince = null; }
}
