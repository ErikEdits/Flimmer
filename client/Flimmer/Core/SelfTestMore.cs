using System.IO;
using System.Text.Json.Nodes;
using Flimmer.Player;
using Flimmer.Views;

namespace Flimmer.Core;

/// <summary>Self test parts for photos, books and live TV (no window, no sound).</summary>
public static partial class SelfTest
{
    private static bool Skip(string name) => (Environment.GetEnvironmentVariable("FLIMMER_SELFTEST_SKIP") ?? "").Split(',').Contains(name);

    /// <summary>
    /// Parallel streaming (StreamBooster): what mpv gets must be exactly the file, for every kind of request mpv makes
    /// (from the start, jumps, a range, the last bytes, two readers at once, a reader that stops early).
    /// Runs with 64 KB parts, so the 4 MB test file is about 65 parts.
    /// </summary>
    private static async Task ParallelStreamAsync(PlayEntry entry)
    {
        var up = StreamBooster.UpstreamOf(entry.Url);
        Check("parallel stream: player URL goes through Flimmer", up != null, StreamBooster.Connections + " connections");
        if (up == null) return;
        StreamBooster.Reset();
        StreamBooster.TestChunkSize = 64 * 1024;
        StreamBooster.MaxParallelSeen = 0;
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            var file = await http.GetByteArrayAsync(up);
            var whole = await http.GetByteArrayAsync(entry.Url);
            Check("parallel stream: whole file identical", whole.AsSpan().SequenceEqual(file), $"{file.Length / 1024} KB, up to {StreamBooster.MaxParallelSeen} parts at once");
            Check("parallel stream: several connections used", StreamBooster.MaxParallelSeen == StreamBooster.Connections, StreamBooster.MaxParallelSeen.ToString());

            async Task<(int code, byte[] body)> RangeAsync(string range)
            {
                using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, entry.Url);
                req.Headers.TryAddWithoutValidation("Range", range);
                using var res = await http.SendAsync(req);
                return ((int)res.StatusCode, await res.Content.ReadAsByteArrayAsync());
            }
            var rnd = new Random(7);
            var bad = new List<string>();
            for (var i = 0; i < 15; i++)
            {
                var a = rnd.NextInt64(file.Length);
                var len = rnd.Next(1, 400_000);
                var (spec, from, to) = (i % 3) switch
                {
                    0 => ($"bytes={a}-", a, file.Length - 1L),
                    1 => ($"bytes={a}-{a + len - 1}", a, Math.Min(file.Length - 1L, a + len - 1)),
                    _ => ($"bytes=-{len}", Math.Max(0, file.Length - (long)len), file.Length - 1L),
                };
                var (code, got) = await RangeAsync(spec);
                if (code != 206 || !got.AsSpan().SequenceEqual(file.AsSpan((int)from, (int)(to - from + 1)))) bad.Add($"{spec}→{code}/{got.Length}");
            }
            Check("parallel stream: jumps and ranges identical", bad.Count == 0, bad.Count == 0 ? "15/15" : string.Join(", ", bad));
            var (c416, _) = await RangeAsync($"bytes={file.Length + 10}-");
            Check("parallel stream: range behind the end", c416 == 416, c416.ToString());

            // two readers at once (mpv plus the preloaded next episode / a jump while the old read still runs)
            var both = await Task.WhenAll(RangeAsync($"bytes={file.Length / 3}-"), RangeAsync("bytes=0-"));
            Check("parallel stream: two readers at once",
                both[0].body.AsSpan().SequenceEqual(file.AsSpan(file.Length / 3)) && both[1].body.AsSpan().SequenceEqual(file));

            // a reader that stops early (mpv jumps away) leaves nothing broken
            using (var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, entry.Url))
            using (var res = await http.SendAsync(req, System.Net.Http.HttpCompletionOption.ResponseHeadersRead))
            await using (var st = await res.Content.ReadAsStreamAsync())
            {
                var tmp = new byte[100_000];
                await st.ReadAtLeastAsync(tmp, tmp.Length);
            }
            var again = await http.GetByteArrayAsync(entry.Url);
            Check("parallel stream: identical after an aborted read", again.AsSpan().SequenceEqual(file));
        }
        finally
        {
            StreamBooster.TestChunkSize = null;
            StreamBooster.Reset();
        }
    }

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
    // ------------------------------------------------------------ cast (fake TV + fake Chromecast from test/fake_cast.py)

    private static async Task<System.Text.Json.JsonElement> FakeCastStateAsync()
    {
        using var http = new System.Net.Http.HttpClient();
        var text = await http.GetStringAsync("http://127.0.0.1:8210/state");
        return System.Text.Json.JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string J(System.Text.Json.JsonElement e, string dev, string key) =>
        e.GetProperty(dev).TryGetProperty(key, out var v) ? (v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() ?? "" : v.ToString()) : "";

    private static async Task CastOnlineAsync()
    {
        using (var http = new System.Net.Http.HttpClient()) await http.GetStringAsync("http://127.0.0.1:8210/reset");
        var api = AppState.Api!;
        var (ep1, movie) = await TitlesAsync();
        var other = await FindAsync("Movie", "Your Name");
        var found = await Flimmer.Core.Cast.CastSession.SearchAsync();
        var tv = found.FirstOrDefault(d => d.Kind == Flimmer.Core.Cast.CastKind.Dlna && d.Name == "Test-Fernseher");
        var cc = found.FirstOrDefault(d => d.Kind == Flimmer.Core.Cast.CastKind.Chromecast && d.Name == "Test-Chromecast");
        Check("cast: TV found (DLNA/SSDP)", tv != null, string.Join(", ", found.Select(d => d.Name)));
        Check("cast: Chromecast found (mDNS)", cc != null, cc?.Host + ":" + cc?.Port);
        if (tv == null || cc == null) return;

        // ---- DLNA TV, streamed from the server through the relay
        await Flimmer.Core.Cast.CastSession.SelectAsync(tv);
        await Player.PlayerLauncher.PlayAsync(other, fromStart: true);
        Check("cast: play goes to the TV, not to the player", Player.PlayerLauncher.Current == null && Flimmer.Core.Cast.CastSession.Current?.Id == other.Id);
        var ok = await WaitFor(async () => J(await FakeCastStateAsync(), "dlna", "state") == "PLAYING", 20);
        var st = await FakeCastStateAsync();
        Check("cast: TV got the video and plays", ok, J(st, "dlna", "state"));
        Check("cast: TV got title metadata", J(st, "dlna", "meta").Contains("Your Name"), J(st, "dlna", "meta").Length + " chars");
        ok = await WaitFor(async () => (await FakeCastStateAsync()).GetProperty("dlna").GetProperty("fetch").ValueKind == System.Text.Json.JsonValueKind.Object, 30);
        st = await FakeCastStateAsync();
        var f = st.GetProperty("dlna").GetProperty("fetch");
        Check("cast: TV loads the video through Flimmer's relay", ok && f.TryGetProperty("bytes", out var b1) && b1.GetInt32() > 100_000 && f.GetProperty("status").GetInt32() is 200 or 206,
            f.ToString().Length > 200 ? f.ToString()[..200] : f.ToString());
        Check("cast: relay hides the server address and needs the key", !J(st, "dlna", "uri").Contains(api.BaseUrl) && J(st, "dlna", "uri").Split('/').Length > 4, J(st, "dlna", "uri").Split('?')[0]);
        Check("cast: position comes back from the TV", await WaitFor(() => Flimmer.Core.Cast.CastSession.Status.State == Flimmer.Core.Cast.CastState.Playing && Flimmer.Core.Cast.CastSession.Status.Position >= 1, 10),
            $"{Flimmer.Core.Cast.CastSession.Status.State} {Flimmer.Core.Cast.CastSession.Status.Position:0.0} s");
        await Flimmer.Core.Cast.CastSession.TogglePauseAsync();
        Check("cast: pause reaches the TV", J(await FakeCastStateAsync(), "dlna", "state") == "PAUSED_PLAYBACK");
        await Flimmer.Core.Cast.CastSession.SeekAsync(42);
        Check("cast: seek reaches the TV", J(await FakeCastStateAsync(), "dlna", "seek") == "0:00:42");
        await Flimmer.Core.Cast.CastSession.SetVolumeAsync(35);
        Check("cast: volume reaches the TV", J(await FakeCastStateAsync(), "dlna", "volume") == "35");
        await Flimmer.Core.Cast.CastSession.TogglePauseAsync();
        await Task.Delay(11500); // a progress report goes out every 10 s
        var sessions = await api.GetSessionsAsync();
        var mine = sessions.FirstOrDefault(s => s.NowPlayingItem?.Id == other.Id);
        Check("cast: the server sees what plays on the TV", mine != null, string.Join(", ", sessions.Select(s => s.Client + ":" + s.NowPlayingItem?.Name)));
        await Flimmer.Core.Cast.CastSession.StopAsync();
        st = await FakeCastStateAsync();
        Check("cast: stop reaches the TV", J(st, "dlna", "state") == "STOPPED" && Flimmer.Core.Cast.CastSession.Current == null, J(st, "dlna", "state"));
        // (Jellyfin keeps no resume point for videos under 5 minutes, so the stop itself is checked)
        sessions = await api.GetSessionsAsync();
        Check("cast: the server got the stop", sessions.All(s => s.NowPlayingItem?.Id != other.Id), string.Join(", ", sessions.Select(s => s.Client + ":" + s.NowPlayingItem?.Name)));
        Check("cast: position kept for resuming", (other.UserData?.PlaybackPositionTicks ?? 0) > 40 * TimeSpan.TicksPerSecond, $"{(other.UserData?.PlaybackPositionTicks ?? 0) / TimeSpan.TicksPerSecond} s");

        // ---- next episode when the TV reaches the end
        var eps = (await api.GetEpisodesAsync(ep1.SeriesId!)).Where(e => e.LocationType != "Virtual").ToList();
        await Player.PlayerLauncher.PlayAsync(ep1, fromStart: true);
        await WaitFor(async () => J(await FakeCastStateAsync(), "dlna", "state") == "PLAYING", 20);
        await WaitFor(() => Flimmer.Core.Cast.CastSession.Status.Position >= 1, 10);
        using (var http = new System.Net.Http.HttpClient()) await http.GetStringAsync("http://127.0.0.1:8210/end");
        var second = eps.Count > 1 ? eps[eps.FindIndex(e => e.Id == ep1.Id) + 1] : null;
        Check("cast: end of the episode starts the next one on the TV", second != null && await WaitFor(() => Flimmer.Core.Cast.CastSession.Current?.Id == second.Id, 20)
            && await WaitFor(async () => J(await FakeCastStateAsync(), "dlna", "state") == "PLAYING", 20), Flimmer.Core.Cast.CastSession.Current?.Name);
        var ep1After = await api.GetItemAsync(ep1.Id);
        Check("cast: finished episode marked as watched", ep1After.UserData?.Played == true);
        await Flimmer.Core.Cast.CastSession.StopAsync();
        try { await api.MarkUnplayedAsync(ep1.Id); } catch { }

        // ---- Chromecast with a downloaded file (served by Flimmer itself)
        await Flimmer.Core.Cast.CastSession.SelectAsync(cc);
        var downloaded = OfflineStore.Playable(movie.Id) != null;
        await Player.PlayerLauncher.PlayAsync(movie, fromStart: true);
        ok = await WaitFor(async () => (await FakeCastStateAsync()).GetProperty("cast").GetProperty("fetch").ValueKind == System.Text.Json.JsonValueKind.Object, 30);
        st = await FakeCastStateAsync();
        f = st.GetProperty("cast").GetProperty("fetch");
        Check("cast: Chromecast app started and video loaded", J(st, "cast", "launched") == "True" && J(st, "cast", "types").Contains("LOAD"), J(st, "cast", "types"));
        Check($"cast: Chromecast loads the {(downloaded ? "downloaded file" : "video")} through the relay", ok && f.TryGetProperty("bytes", out var b2) && b2.GetInt32() > 100_000,
            f.ToString().Length > 200 ? f.ToString()[..200] : f.ToString());
        Check("cast: Chromecast plays", await WaitFor(() => Flimmer.Core.Cast.CastSession.Status.State == Flimmer.Core.Cast.CastState.Playing, 10), Flimmer.Core.Cast.CastSession.Status.State.ToString());
        await Flimmer.Core.Cast.CastSession.TogglePauseAsync();
        Check("cast: Chromecast pause", J(await FakeCastStateAsync(), "cast", "state") == "PAUSED");
        await Flimmer.Core.Cast.CastSession.SeekAsync(30);
        Check("cast: Chromecast seek", J(await FakeCastStateAsync(), "cast", "seek").StartsWith("30"));
        await Flimmer.Core.Cast.CastSession.SetVolumeAsync(60);
        Check("cast: Chromecast volume", J(await FakeCastStateAsync(), "cast", "volume") == "60");

        // ---- Chromecast with conversion (HLS from the server through the relay)
        AppState.Prefs.CastAlwaysConvert = true;
        using (var http = new System.Net.Http.HttpClient()) await http.GetStringAsync("http://127.0.0.1:8210/reset");
        await Flimmer.Core.Cast.CastSession.SelectAsync(null);
        await Flimmer.Core.Cast.CastSession.SelectAsync(cc);
        await Player.PlayerLauncher.PlayAsync(other, fromStart: true);
        ok = await WaitFor(async () => (await FakeCastStateAsync()).GetProperty("cast").GetProperty("fetch").ValueKind == System.Text.Json.JsonValueKind.Object, 120);
        st = await FakeCastStateAsync();
        f = st.GetProperty("cast").GetProperty("fetch");
        Check("cast: converted stream (HLS) reaches the Chromecast", ok && f.TryGetProperty("segment_bytes", out var sb) && sb.GetInt32() > 10_000,
            f.ToString().Length > 260 ? f.ToString()[..260] : f.ToString());
        AppState.Prefs.CastAlwaysConvert = false;
        await Flimmer.Core.Cast.CastSession.SelectAsync(null);
        st = await FakeCastStateAsync();
        Check("cast: back to this PC stops the Chromecast", Flimmer.Core.Cast.CastSession.Device == null && J(st, "cast", "state") == "IDLE", J(st, "cast", "state"));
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
