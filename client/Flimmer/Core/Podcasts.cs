using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Flimmer.Core;

/// <summary>A subscribed podcast (stored with the account settings, so every PC has the same list).</summary>
public sealed class PodcastSub
{
    public string FeedUrl { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Author { get; set; }
    public string? ImageUrl { get; set; }
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    public bool AutoDownload { get; set; }
}

/// <summary>Listening position of one podcast episode (seconds), also with the account settings.</summary>
public sealed class PodcastPos
{
    public double Seconds { get; set; }
    public bool Played { get; set; }
    public DateTime Utc { get; set; } = DateTime.UtcNow;
}

public sealed class PodcastFeed
{
    public string FeedUrl { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Author { get; set; }
    public string? ImageUrl { get; set; }
    public string? Description { get; set; }
    public string? Link { get; set; }
    public DateTime FetchedUtc { get; set; }
    public List<PodcastEpisode> Episodes { get; set; } = new();
}

public sealed class PodcastEpisode
{
    public string Id { get; set; } = "";       // "pod" + hash of feed + guid
    public string Guid { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public DateTime? Published { get; set; }
    public string Url { get; set; } = "";       // enclosure
    public string? Type { get; set; }
    public long? Bytes { get; set; }
    public double? Seconds { get; set; }
    public string? ImageUrl { get; set; }
}

/// <summary>This PC only: downloaded episodes and when each feed was last checked.</summary>
public sealed class PodcastLocal
{
    public Dictionary<string, string> Files { get; set; } = new();
    public Dictionary<string, string> NewestSeen { get; set; } = new(); // feed → id of the newest episode already announced
    public DateTime LastCheckUtc { get; set; }
}

public sealed class PodcastSearchHit
{
    public string Title { get; set; } = "";
    public string? Author { get; set; }
    public string FeedUrl { get; set; } = "";
    public string? ImageUrl { get; set; }
}

/// <summary>Podcasts from RSS feeds: subscriptions, episodes, positions, downloads and new-episode checks. Independent of Jellyfin.</summary>
public static class Podcasts
{
    private static readonly HttpClient Http = CreateHttp();
    private static PodcastLocal? _local;
    private static readonly SemaphoreSlim DlGate = new(2, 2);

    public static event Action? Changed;
    public static event Action<string, double>? DownloadProgress; // episode id, 0..1

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"{Branding.AppName}/{JellyfinApi.ClientVersion} (podcast client)");
        return h;
    }

    private static string LocalFile => Path.Combine(Paths.Root, "podcasts.json");
    public static PodcastLocal Local => _local ??= Json.Load<PodcastLocal>(LocalFile) ?? new PodcastLocal();
    private static void SaveLocal() => Json.Save(LocalFile, Local);

    public static List<PodcastSub> Subscriptions => AppState.Prefs.Podcasts;

    public static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..16].ToLowerInvariant();

    // ------------------------------------------------------------ feeds

    private static string CacheFile(string feedUrl) => Path.Combine(Paths.Ensure(Path.Combine(Paths.Cache, "podcasts")), Hash(feedUrl) + ".json");

    /// <summary>The feed from the cache (offline) or freshly loaded.</summary>
    public static async Task<PodcastFeed> GetFeedAsync(string feedUrl, bool refresh = true)
    {
        var cached = Json.Load<PodcastFeed>(CacheFile(feedUrl));
        if (!refresh && cached != null) return cached;
        try
        {
            var xml = await Http.GetStringAsync(feedUrl);
            var feed = Parse(feedUrl, xml);
            Json.Save(CacheFile(feedUrl), feed);
            return feed;
        }
        catch (Exception ex) when (cached != null)
        {
            Log.Warn($"podcast {feedUrl}: {ex.Message} (using the saved copy)");
            return cached;
        }
    }

    public static PodcastFeed Parse(string feedUrl, string xml)
    {
        var doc = XDocument.Parse(xml);
        XNamespace it = "http://www.itunes.com/dtds/podcast-1.0.dtd";
        var ch = doc.Root?.Element("channel") ?? throw new InvalidDataException("no RSS channel");
        string? Txt(XElement e, XName n) => e.Element(n)?.Value.Trim() is { Length: > 0 } v ? v : null;
        var feed = new PodcastFeed
        {
            FeedUrl = feedUrl,
            Title = Txt(ch, "title") ?? feedUrl,
            Author = Txt(ch, it + "author") ?? Txt(ch, "managingEditor"),
            ImageUrl = ch.Element(it + "image")?.Attribute("href")?.Value ?? ch.Element("image")?.Element("url")?.Value,
            Description = StripHtml(Txt(ch, it + "summary") ?? Txt(ch, "description")),
            Link = Txt(ch, "link"),
            FetchedUtc = DateTime.UtcNow,
        };
        foreach (var item in ch.Elements("item"))
        {
            var enc = item.Element("enclosure");
            var url = enc?.Attribute("url")?.Value;
            if (string.IsNullOrEmpty(url)) continue;
            var guid = Txt(item, "guid") ?? url;
            feed.Episodes.Add(new PodcastEpisode
            {
                Id = "pod" + Hash(feedUrl + "\n" + guid),
                Guid = guid,
                Title = Txt(item, "title") ?? "?",
                Description = StripHtml(Txt(item, it + "summary") ?? Txt(item, "description")),
                Published = ParseDate(Txt(item, "pubDate")),
                Url = url,
                Type = enc?.Attribute("type")?.Value,
                Bytes = long.TryParse(enc?.Attribute("length")?.Value, out var b) && b > 0 ? b : null,
                Seconds = ParseDuration(Txt(item, it + "duration")),
                ImageUrl = item.Element(it + "image")?.Attribute("href")?.Value,
            });
        }
        feed.Episodes = feed.Episodes.OrderByDescending(e => e.Published ?? DateTime.MinValue).ToList();
        return feed;
    }

    private static DateTime? ParseDate(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        // RFC 822 like "Tue, 03 Jun 2025 08:00:00 +0200" or "... GMT"
        var t = s.Replace("GMT", "+0000").Replace("UTC", "+0000").Replace("EST", "-0500").Replace("EDT", "-0400").Replace("PST", "-0800").Replace("PDT", "-0700");
        string[] fmts = { "ddd, d MMM yyyy HH:mm:ss zzz", "ddd, dd MMM yyyy HH:mm:ss zzz", "d MMM yyyy HH:mm:ss zzz", "ddd, d MMM yyyy HH:mm zzz", "ddd, dd MMM yyyy HH:mm:ss" };
        t = System.Text.RegularExpressions.Regex.Replace(t, @"([+-]\d\d)(\d\d)$", "$1:$2");
        if (DateTimeOffset.TryParseExact(t, fmts, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out var d)) return d.UtcDateTime;
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out d)) return d.UtcDateTime;
        return null;
    }

    private static double? ParseDuration(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var sec)) return sec;
        var parts = s.Split(':');
        double total = 0;
        foreach (var p in parts)
        {
            if (!double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
            total = total * 60 + v;
        }
        return total;
    }

    private static string? StripHtml(string? s)
    {
        if (s == null) return null;
        s = System.Text.RegularExpressions.Regex.Replace(s, "<br\\s*/?>|</p>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, "<[^>]+>", "");
        return System.Net.WebUtility.HtmlDecode(s).Trim();
    }

    // ------------------------------------------------------------ subscriptions

    public static bool IsSubscribed(string feedUrl) => Subscriptions.Any(s => s.FeedUrl == feedUrl);

    public static async Task<PodcastFeed> SubscribeAsync(string feedUrl)
    {
        feedUrl = feedUrl.Trim();
        if (!Uri.TryCreate(feedUrl, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) throw new ArgumentException(Loc.T("Pod.BadUrl"));
        var feed = await GetFeedAsync(feedUrl);
        if (!IsSubscribed(feedUrl))
        {
            Subscriptions.Add(new PodcastSub { FeedUrl = feedUrl, Title = feed.Title, Author = feed.Author, ImageUrl = feed.ImageUrl });
            AppState.SavePrefs();
        }
        // what exists now is not "new"
        if (feed.Episodes.FirstOrDefault() is { } newest) { Local.NewestSeen[feedUrl] = newest.Id; SaveLocal(); }
        Changed?.Invoke();
        return feed;
    }

    public static void Unsubscribe(string feedUrl)
    {
        Subscriptions.RemoveAll(s => s.FeedUrl == feedUrl);
        AppState.SavePrefs();
        Changed?.Invoke();
    }

    /// <summary>Podcast search (Apple's public podcast directory). Only the search words are sent.</summary>
    public static async Task<List<PodcastSearchHit>> SearchAsync(string term)
    {
        var url = $"https://itunes.apple.com/search?media=podcast&limit=25&term={Uri.EscapeDataString(term)}";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
        var list = new List<PodcastSearchHit>();
        foreach (var r in doc.RootElement.GetProperty("results").EnumerateArray())
        {
            if (!r.TryGetProperty("feedUrl", out var f) || f.GetString() is not { Length: > 0 } feed) continue;
            list.Add(new PodcastSearchHit
            {
                Title = r.TryGetProperty("collectionName", out var n) ? n.GetString() ?? "" : "",
                Author = r.TryGetProperty("artistName", out var a) ? a.GetString() : null,
                FeedUrl = feed,
                ImageUrl = r.TryGetProperty("artworkUrl600", out var i) ? i.GetString() : null,
            });
        }
        return list;
    }

    // ------------------------------------------------------------ positions

    public static PodcastPos? Position(string episodeId) => AppState.Prefs.PodcastProgress.GetValueOrDefault(episodeId);

    public static void SavePosition(string episodeId, double seconds, bool played, bool save = true)
    {
        var map = AppState.Prefs.PodcastProgress;
        map[episodeId] = new PodcastPos { Seconds = played ? 0 : seconds, Played = played || (map.GetValueOrDefault(episodeId)?.Played ?? false) && seconds < 1, Utc = DateTime.UtcNow };
        if (played) map[episodeId].Played = true;
        // keep the settings small: only the 400 most recent positions
        if (map.Count > 400)
            foreach (var old in map.OrderBy(kv => kv.Value.Utc).Take(map.Count - 400).Select(kv => kv.Key).ToList()) map.Remove(old);
        if (save) AppState.SavePrefs();
        Changed?.Invoke();
    }

    public static void SetPlayed(string episodeId, bool played) => SavePosition(episodeId, 0, played);

    // ------------------------------------------------------------ playing (as items for the music player)

    public static BaseItem ToItem(PodcastFeed feed, PodcastEpisode e) => new()
    {
        Id = e.Id,
        Type = "PodcastEpisode",
        Name = e.Title,
        Album = feed.Title,
        AlbumArtist = feed.Author,
        Artists = feed.Author != null ? new List<string> { feed.Author } : new(),
        Path = e.Url,
        PodcastFeed = feed.FeedUrl,
        RunTimeTicks = e.Seconds is double s ? (long)(s * TimeSpan.TicksPerSecond) : null,
        PremiereDate = e.Published,
        Overview = e.Description,
        HasLyrics = false,
        PosterUrl = e.ImageUrl ?? feed.ImageUrl,
    };

    public static bool IsPodcast(BaseItem i) => i.Type == "PodcastEpisode";

    /// <summary>Downloaded file if there is one, else the web address.</summary>
    public static string UrlFor(BaseItem i) => LocalPath(i.Id) ?? i.Path ?? "";

    // ------------------------------------------------------------ downloads

    public static string? LocalPath(string episodeId) => Local.Files.TryGetValue(episodeId, out var f) && File.Exists(f) ? f : null;
    public static bool IsDownloading(string episodeId) => Running.ContainsKey(episodeId);
    private static readonly Dictionary<string, CancellationTokenSource> Running = new();

    public static async Task DownloadAsync(PodcastFeed feed, PodcastEpisode e)
    {
        if (LocalPath(e.Id) != null || Running.ContainsKey(e.Id)) return;
        var cts = new CancellationTokenSource();
        Running[e.Id] = cts;
        Changed?.Invoke();
        await DlGate.WaitAsync();
        try
        {
            var dir = Paths.Ensure(Path.Combine(AppState.Device.DownloadFolder, "Podcasts", DownloadManager.Sanitize(feed.Title)));
            var ext = Path.GetExtension(new Uri(e.Url).AbsolutePath) is { Length: > 1 and < 6 } x ? x : ".mp3";
            var file = Path.Combine(dir, DownloadManager.Sanitize($"{e.Published?.ToLocalTime():yyyy-MM-dd} {e.Title}") + ext);
            var part = file + ".part";
            using (var res = await Http.GetAsync(e.Url, HttpCompletionOption.ResponseHeadersRead, cts.Token))
            {
                res.EnsureSuccessStatusCode();
                var total = res.Content.Headers.ContentLength ?? e.Bytes ?? 0;
                await using var input = await res.Content.ReadAsStreamAsync(cts.Token);
                await using var output = File.Create(part);
                var buf = new byte[1 << 16];
                long have = 0;
                int n;
                var last = DateTime.UtcNow;
                while ((n = await input.ReadAsync(buf, cts.Token)) > 0)
                {
                    await output.WriteAsync(buf.AsMemory(0, n), cts.Token);
                    have += n;
                    if (total > 0 && (DateTime.UtcNow - last).TotalMilliseconds > 400)
                    {
                        last = DateTime.UtcNow;
                        DownloadProgress?.Invoke(e.Id, have / (double)total);
                    }
                }
            }
            File.Move(part, file, true);
            Local.Files[e.Id] = file;
            SaveLocal();
            Log.Info($"podcast downloaded: {e.Title}");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Warn($"podcast download {e.Title}: {ex.Message}"); throw; }
        finally
        {
            DlGate.Release();
            Running.Remove(e.Id);
            Changed?.Invoke();
        }
    }

    public static void CancelDownload(string episodeId)
    {
        if (Running.TryGetValue(episodeId, out var c)) c.Cancel();
    }

    public static void DeleteDownload(string episodeId)
    {
        if (Local.Files.Remove(episodeId, out var f))
        {
            try { File.Delete(f); } catch (Exception ex) { Log.Warn("delete podcast file: " + ex.Message); }
            SaveLocal();
            Changed?.Invoke();
        }
    }

    // ------------------------------------------------------------ new episodes

    /// <summary>Checks all subscriptions (at most every 2 hours): announces new episodes, downloads them if wanted.</summary>
    public static async Task CheckNewAsync(bool force = false, Action<string, string>? notify = null)
    {
        if (Subscriptions.Count == 0 || (!force && DateTime.UtcNow - Local.LastCheckUtc < TimeSpan.FromHours(2))) return;
        Local.LastCheckUtc = DateTime.UtcNow;
        foreach (var sub in Subscriptions.ToList())
        {
            try
            {
                var feed = await GetFeedAsync(sub.FeedUrl);
                var seen = Local.NewestSeen.GetValueOrDefault(sub.FeedUrl);
                var fresh = feed.Episodes.TakeWhile(e => e.Id != seen).ToList();
                if (seen != null && fresh.Count > 0 && fresh.Count < feed.Episodes.Count)
                {
                    notify?.Invoke(feed.Title, fresh.Count == 1 ? fresh[0].Title : string.Format(Loc.T("Pod.NewMany"), fresh.Count));
                    if (sub.AutoDownload) foreach (var e in fresh.Take(3)) _ = DownloadAsync(feed, e);
                }
                if (feed.Episodes.FirstOrDefault() is { } newest) Local.NewestSeen[sub.FeedUrl] = newest.Id;
            }
            catch (Exception ex) { Log.Warn($"podcast check {sub.Title}: {ex.Message}"); }
        }
        SaveLocal();
        Changed?.Invoke();
    }
}
