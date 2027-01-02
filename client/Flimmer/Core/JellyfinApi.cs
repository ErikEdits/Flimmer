using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Flimmer.Core;

public sealed class ApiException : Exception
{
    public HttpStatusCode? Status { get; }
    public ApiException(string message, HttpStatusCode? status = null, Exception? inner = null) : base(message, inner) => Status = status;
}

/// <summary>Thin typed client for the Jellyfin REST API (plus the Flimmer Companion plugin endpoints).</summary>
public sealed class JellyfinApi : IDisposable
{
    public const string ClientName = Branding.AppName;
    public static readonly string ClientVersion = typeof(JellyfinApi).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";

    private readonly HttpClient _http;
    private readonly string _deviceId;
    public string DeviceId => _deviceId;
    private readonly string _deviceName;

    public string BaseUrl { get; private set; }
    public bool AllowInvalidCert { get; }
    public string? Token { get; set; }
    public string? UserId { get; set; }

    public JellyfinApi(string baseUrl, string deviceId, bool allowInvalidCert = false)
    {
        BaseUrl = Normalize(baseUrl);
        AllowInvalidCert = allowInvalidCert;
        _deviceId = deviceId;
        _deviceName = Environment.MachineName;
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(6),
        };
        if (allowInvalidCert)
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
    }

    public static string Normalize(string url)
    {
        url = url.Trim();
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = "http://" + url;
        var uri = new Uri(url);
        // Plain host without port: Jellyfin's default port
        if (uri.IsDefaultPort && uri.Scheme == "http" && !url.Contains(":" + uri.Port) && uri.AbsolutePath == "/")
            url = $"http://{uri.Host}:8096";
        return url.TrimEnd('/');
    }

    public void SetBaseUrl(string url) => BaseUrl = Normalize(url);

    public string AuthHeader
    {
        get
        {
            var h = $"MediaBrowser Client=\"{ClientName}\", Device=\"{Escape(_deviceName)}\", DeviceId=\"{_deviceId}\", Version=\"{ClientVersion}\"";
            if (!string.IsNullOrEmpty(Token)) h += $", Token=\"{Token}\"";
            return h;
        }
    }

    private static string Escape(string s) => s.Replace("\"", "'");

    // ---------------------------------------------------------------- low level

    private HttpRequestMessage Req(HttpMethod method, string path, object? body = null)
    {
        var msg = new HttpRequestMessage(method, BaseUrl + path);
        msg.Headers.TryAddWithoutValidation("Authorization", AuthHeader);
        if (body != null)
        {
            var json = body is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(body, Json.Pascal);
            msg.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        return msg;
    }

    public async Task<T> GetAsync<T>(string path, CancellationToken ct = default)
    {
        using var res = await SendAsync(Req(HttpMethod.Get, path), ct);
        return (await res.Content.ReadFromJsonAsync<T>(Json.Options, ct))!;
    }

    public async Task<string> GetStringAsync(string path, CancellationToken ct = default)
    {
        using var res = await SendAsync(Req(HttpMethod.Get, path), ct);
        return await res.Content.ReadAsStringAsync(ct);
    }

    public async Task<T?> PostAsync<T>(string path, object? body, CancellationToken ct = default)
    {
        using var res = await SendAsync(Req(HttpMethod.Post, path, body ?? new { }), ct);
        if (res.StatusCode == HttpStatusCode.NoContent || res.Content.Headers.ContentLength == 0) return default;
        var text = await res.Content.ReadAsStringAsync(ct);
        return string.IsNullOrWhiteSpace(text) ? default : JsonSerializer.Deserialize<T>(text, Json.Options);
    }

    /// <summary>POST with the answer as text (plugins: the answer may be anything).</summary>
    public async Task<string> PostStringAsync(string path, JsonNode? body, CancellationToken ct = default)
    {
        using var res = await SendAsync(Req(HttpMethod.Post, path, (object?)body ?? new { }), ct);
        return await res.Content.ReadAsStringAsync(ct);
    }

    public async Task PostAsync(string path, object? body = null, CancellationToken ct = default)
    {
        using var res = await SendAsync(Req(HttpMethod.Post, path, body), ct);
    }

    public async Task DeleteAsync(string path, CancellationToken ct = default)
    {
        using var res = await SendAsync(Req(HttpMethod.Delete, path), ct);
    }

    /// <summary>
    /// FLIMMER_READONLY=1 (only with FLIMMER_HOME, e.g. a copy of a real profile for recording a video):
    /// nothing on the server changes. Only reading and starting a stream are sent; every other POST/DELETE
    /// (progress, watched, favourites, settings, offline sync, ...) is answered locally with "204".
    /// </summary>
    public static bool ReadOnly => Environment.GetEnvironmentVariable("FLIMMER_HOME") != null
        && Environment.GetEnvironmentVariable("FLIMMER_READONLY") == "1";

    private static bool AllowedWhenReadOnly(HttpRequestMessage msg) =>
        msg.Method == HttpMethod.Get || msg.Method == HttpMethod.Head
        || msg.RequestUri?.AbsolutePath.EndsWith("/PlaybackInfo", StringComparison.OrdinalIgnoreCase) == true;

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage msg, CancellationToken ct)
    {
        if (ReadOnly && !AllowedWhenReadOnly(msg))
        {
            Log.Info($"read-only: not sent {msg.Method} {msg.RequestUri?.AbsolutePath}");
            return new HttpResponseMessage(HttpStatusCode.NoContent) { Content = new ByteArrayContent(Array.Empty<byte>()) };
        }
        HttpResponseMessage res;
        try
        {
            res = await _http.SendAsync(msg, ct);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ApiException(Loc.T("Err.Timeout"), null, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new ApiException(Loc.T("Err.NoConnection"), null, ex);
        }
        finally
        {
            msg.Dispose();
        }
        if (!res.IsSuccessStatusCode)
        {
            var status = res.StatusCode;
            var text = "";
            try { text = await res.Content.ReadAsStringAsync(ct); } catch { }
            res.Dispose();
            var human = status switch
            {
                HttpStatusCode.Unauthorized => Loc.T("Err.Unauthorized"),
                HttpStatusCode.Forbidden => Loc.T("Err.Forbidden"),
                HttpStatusCode.NotFound => Loc.T("Err.NotFound"),
                _ => Loc.T("Err.Server") + $" ({(int)status})",
            };
            Log.Warn($"{msg.Method} {msg.RequestUri?.AbsolutePath} -> {(int)status} {text}");
            throw new ApiException(human, status);
        }
        return res;
    }

    public async Task<Stream> OpenStreamAsync(string pathOrUrl, long fromByte, CancellationToken ct)
    {
        var url = pathOrUrl.StartsWith("http") ? pathOrUrl : BaseUrl + pathOrUrl;
        var msg = new HttpRequestMessage(HttpMethod.Get, url);
        msg.Headers.TryAddWithoutValidation("Authorization", AuthHeader);
        if (fromByte > 0) msg.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(fromByte, null);
        var res = await _http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!res.IsSuccessStatusCode)
        {
            var code = res.StatusCode;
            res.Dispose();
            throw new ApiException(Loc.T("Err.Server") + $" ({(int)code})", code);
        }
        return new ResponseStream(res, await res.Content.ReadAsStreamAsync(ct));
    }

    public async Task<(long? length, bool ranged)> ProbeDownloadAsync(string path, long fromByte, CancellationToken ct)
    {
        using var msg = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path);
        msg.Headers.TryAddWithoutValidation("Authorization", AuthHeader);
        if (fromByte > 0) msg.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(fromByte, null);
        using var res = await _http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, ct);
        return (res.Content.Headers.ContentLength, res.StatusCode == HttpStatusCode.PartialContent);
    }

    // ---------------------------------------------------------------- system / auth

    public async Task<PublicSystemInfo> GetPublicInfoAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(6));
        return await GetAsync<PublicSystemInfo>("/System/Info/Public", cts.Token);
    }

    public async Task<bool> PingAsync(CancellationToken ct = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(4));
            using var msg = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/System/Ping");
            using var res = await _http.SendAsync(msg, cts.Token);
            return res.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<AuthResult> AuthenticateAsync(string user, string password, CancellationToken ct = default)
    {
        var r = await PostAsync<AuthResult>("/Users/AuthenticateByName", new { Username = user, Pw = password }, ct)
                ?? throw new ApiException(Loc.T("Err.Unauthorized"));
        Token = r.AccessToken;
        UserId = r.User?.Id;
        return r;
    }

    public async Task<bool> QuickConnectEnabledAsync(CancellationToken ct = default)
    {
        try { return await GetAsync<bool>("/QuickConnect/Enabled", ct); }
        catch { return false; }
    }

    public Task<QuickConnectResult> QuickConnectInitiateAsync(CancellationToken ct = default) =>
        PostAsync<QuickConnectResult>("/QuickConnect/Initiate", null, ct)!;

    public Task<QuickConnectResult> QuickConnectStateAsync(string secret, CancellationToken ct = default) =>
        GetAsync<QuickConnectResult>($"/QuickConnect/Connect?secret={Uri.EscapeDataString(secret)}", ct);

    public async Task<AuthResult> QuickConnectAuthenticateAsync(string secret, CancellationToken ct = default)
    {
        var r = await PostAsync<AuthResult>("/Users/AuthenticateWithQuickConnect", new { Secret = secret }, ct)
                ?? throw new ApiException(Loc.T("Err.Unauthorized"));
        Token = r.AccessToken;
        UserId = r.User?.Id;
        return r;
    }

    public Task AuthorizeQuickConnectAsync(string code, CancellationToken ct = default) =>
        PostAsync($"/QuickConnect/Authorize?code={Uri.EscapeDataString(code)}&userId={UserId}", null, ct);

    public Task<UserDto> GetMeAsync(CancellationToken ct = default) => GetAsync<UserDto>("/Users/Me", ct);

    public async Task LogoutAsync()
    {
        try { await PostAsync("/Sessions/Logout"); } catch { }
    }

    // ---------------------------------------------------------------- library

    public const string DefaultFields = "PrimaryImageAspectRatio,Overview,Genres,ProductionYear,DateCreated,ParentId,ProviderIds,ChildCount,RecursiveItemCount,MediaSourceCount,OriginalTitle";

    public async Task<List<BaseItem>> GetViewsAsync(CancellationToken ct = default) =>
        (await GetAsync<ItemsResult>($"/UserViews?userId={UserId}", ct)).Items;

    public async Task<List<BaseItem>> GetResumeAsync(string mediaTypes = "Video", int limit = 24, CancellationToken ct = default) =>
        (await GetAsync<ItemsResult>($"/UserItems/Resume?userId={UserId}&limit={limit}&mediaTypes={mediaTypes}&fields={DefaultFields}&enableImageTypes=Primary,Backdrop,Thumb&imageTypeLimit=1", ct)).Items;

    public async Task<List<BaseItem>> GetNextUpAsync(int limit = 24, string? seriesId = null, CancellationToken ct = default)
    {
        var q = $"/Shows/NextUp?userId={UserId}&limit={limit}&fields={DefaultFields}&enableResumable=false&enableRewatching=false";
        if (seriesId != null) q += $"&seriesId={seriesId}";
        return (await GetAsync<ItemsResult>(q, ct)).Items;
    }

    public Task<List<BaseItem>> GetLatestAsync(string parentId, int limit = 24, CancellationToken ct = default) =>
        GetAsync<List<BaseItem>>($"/Items/Latest?userId={UserId}&parentId={parentId}&limit={limit}&fields={DefaultFields}&groupItems=true", ct);

    public Task<ItemsResult> GetItemsAsync(string query, CancellationToken ct = default) =>
        GetAsync<ItemsResult>($"/Items?userId={UserId}&{query}", ct);

    public Task<BaseItem> GetItemAsync(string id, CancellationToken ct = default) =>
        GetAsync<BaseItem>($"/Items/{id}?userId={UserId}&fields={DefaultFields},People,Chapters,MediaSources,MediaStreams,Studios,Taglines,RemoteTrailers,Trickplay,Tags", ct);

    public async Task<List<BaseItem>> GetSeasonsAsync(string seriesId, CancellationToken ct = default) =>
        (await GetAsync<ItemsResult>($"/Shows/{seriesId}/Seasons?userId={UserId}&fields={DefaultFields}", ct)).Items;

    public async Task<List<BaseItem>> GetEpisodesAsync(string seriesId, string? seasonId = null, CancellationToken ct = default)
    {
        var q = $"/Shows/{seriesId}/Episodes?userId={UserId}&fields={DefaultFields},MediaSources,Chapters";
        if (seasonId != null) q += $"&seasonId={seasonId}";
        return (await GetAsync<ItemsResult>(q, ct)).Items;
    }

    public async Task<List<BaseItem>> GetSimilarAsync(string id, int limit = 16, CancellationToken ct = default) =>
        (await GetAsync<ItemsResult>($"/Items/{id}/Similar?userId={UserId}&limit={limit}&fields={DefaultFields}", ct)).Items;

    public async Task<List<BaseItem>> GetFavoritesAsync(int limit = 24, CancellationToken ct = default) =>
        (await GetItemsAsync($"filters=IsFavorite&recursive=true&includeItemTypes=Movie,Series,Episode,BoxSet&sortBy=SortName&limit={limit}&fields={DefaultFields}", ct)).Items;

    public async Task<List<BaseItem>> GetHistoryAsync(int limit = 100, CancellationToken ct = default) =>
        (await GetItemsAsync($"filters=IsPlayed&recursive=true&includeItemTypes=Movie,Episode&sortBy=DatePlayed&sortOrder=Descending&limit={limit}&fields={DefaultFields}", ct)).Items;

    public async Task<List<BaseItem>> GetPersonItemsAsync(string personId, CancellationToken ct = default) =>
        (await GetItemsAsync($"personIds={personId}&recursive=true&includeItemTypes=Movie,Series&sortBy=ProductionYear,SortName&sortOrder=Descending&fields={DefaultFields}", ct)).Items;

    public async Task<List<BaseItem>> SearchAsync(string term, CancellationToken ct = default) =>
        (await GetItemsAsync($"searchTerm={Uri.EscapeDataString(term)}&recursive=true&includeItemTypes=Movie,Series,Episode,BoxSet,MusicAlbum,Audio,MusicArtist,Book,PhotoAlbum,Photo,TvChannel&limit=60&fields={DefaultFields}", ct)).Items;

    public async Task<List<BaseItem>> SearchPeopleAsync(string term, CancellationToken ct = default) =>
        (await GetAsync<ItemsResult>($"/Persons?userId={UserId}&searchTerm={Uri.EscapeDataString(term)}&limit=20", ct)).Items;

    public async Task<List<BaseItem>> GetGenresAsync(string parentId, CancellationToken ct = default) =>
        (await GetAsync<ItemsResult>($"/Genres?userId={UserId}&parentId={parentId}&sortBy=SortName", ct)).Items;

    // ---------------------------------------------------------------- user data

    public Task<UserItemData> MarkPlayedAsync(string id, CancellationToken ct = default) =>
        PostAsync<UserItemData>($"/UserPlayedItems/{id}?userId={UserId}", null, ct)!;

    public async Task MarkUnplayedAsync(string id, CancellationToken ct = default) =>
        await DeleteAsync($"/UserPlayedItems/{id}?userId={UserId}", ct);

    public async Task SetFavoriteAsync(string id, bool fav, CancellationToken ct = default)
    {
        if (fav) await PostAsync($"/UserFavoriteItems/{id}?userId={UserId}", null, ct);
        else await DeleteAsync($"/UserFavoriteItems/{id}?userId={UserId}", ct);
    }

    public Task<UserItemData> GetUserDataAsync(string id, CancellationToken ct = default) =>
        GetAsync<UserItemData>($"/UserItems/{id}/UserData?userId={UserId}", ct);

    /// <summary>Sets position/played state directly (used by the offline sync).</summary>
    public Task UpdateUserDataAsync(string id, long positionTicks, bool played, DateTime lastPlayedUtc, CancellationToken ct = default) =>
        PostAsync($"/UserItems/{id}/UserData?userId={UserId}", new
        {
            PlaybackPositionTicks = positionTicks,
            Played = played,
            LastPlayedDate = lastPlayedUtc,
        }, ct);

    public Task SetRatingAsync(string id, double? rating, CancellationToken ct = default) =>
        PostAsync($"/UserItems/{id}/UserData?userId={UserId}", new { Rating = rating }, ct);

    // ---------------------------------------------------------------- playback

    public Task<PlaybackInfoResponse> GetPlaybackInfoAsync(string itemId, long maxBitrate, bool preferDirect, int? audioIndex = null, int? subIndex = null, string? mediaSourceId = null, CancellationToken ct = default)
    {
        var body = new
        {
            UserId,
            MaxStreamingBitrate = maxBitrate,
            EnableDirectPlay = preferDirect,
            EnableDirectStream = preferDirect,
            EnableTranscoding = true,
            AllowVideoStreamCopy = true,
            AllowAudioStreamCopy = true,
            AudioStreamIndex = audioIndex,
            SubtitleStreamIndex = subIndex,
            MediaSourceId = mediaSourceId,
            AutoOpenLiveStream = true,
            DeviceProfile = DeviceProfiles.Mpv(maxBitrate),
        };
        return PostAsync<PlaybackInfoResponse>($"/Items/{itemId}/PlaybackInfo?userId={UserId}", body, ct)!;
    }

    public string DirectStreamUrl(string itemId, string mediaSourceId, string? container = null) =>
        $"{BaseUrl}/Videos/{itemId}/stream{(container != null ? "." + container : "")}?static=true&mediaSourceId={mediaSourceId}&deviceId={_deviceId}&api_key={Token}";

    public string AbsoluteUrl(string relative) =>
        relative.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? relative : BaseUrl + (relative.StartsWith('/') ? "" : "/") + relative;

    public string WithToken(string url) => url.Contains("api_key=") ? url : url + (url.Contains('?') ? "&" : "?") + "api_key=" + Token;

    public Task ReportStartAsync(object info) => PostAsync("/Sessions/Playing", info);
    public Task ReportProgressAsync(object info) => PostAsync("/Sessions/Playing/Progress", info);
    public Task ReportStoppedAsync(object info) => PostAsync("/Sessions/Playing/Stopped", info);

    public async Task<List<MediaSegment>> GetSegmentsAsync(string itemId, CancellationToken ct = default)
    {
        try { return (await GetAsync<MediaSegmentsResult>($"/MediaSegments/{itemId}", ct)).Items; }
        catch { return new(); }
    }

    public string TrickplayTileUrl(string itemId, int width, int index, string mediaSourceId) =>
        $"{BaseUrl}/Videos/{itemId}/Trickplay/{width}/{index}.jpg?mediaSourceId={mediaSourceId}&api_key={Token}";

    // ------------------------------------------------------------ music
    public const string MusicFields = "PrimaryImageAspectRatio,Genres,ProductionYear,DateCreated,ParentId,ChildCount,MediaSources,UserData";

    public async Task<List<BaseItem>> GetAlbumTracksAsync(string albumId, CancellationToken ct = default) =>
        (await GetItemsAsync($"parentId={albumId}&includeItemTypes=Audio&recursive=true&sortBy=ParentIndexNumber,IndexNumber,SortName&fields={MusicFields}", ct)).Items;

    public async Task<List<BaseItem>> GetArtistAlbumsAsync(string artistId, CancellationToken ct = default) =>
        (await GetItemsAsync($"albumArtistIds={artistId}&includeItemTypes=MusicAlbum&recursive=true&sortBy=ProductionYear,SortName&sortOrder=Descending&fields={MusicFields}", ct)).Items;

    public async Task<List<BaseItem>> GetArtistTracksAsync(string artistId, int limit = 300, CancellationToken ct = default) =>
        (await GetItemsAsync($"artistIds={artistId}&includeItemTypes=Audio&recursive=true&sortBy=Album,ParentIndexNumber,IndexNumber&limit={limit}&fields={MusicFields}", ct)).Items;

    public async Task<List<BaseItem>> GetMusicAsync(string parentId, string type, string sortBy = "SortName", int limit = 500, string? extra = null, CancellationToken ct = default) =>
        (await GetItemsAsync($"parentId={parentId}&includeItemTypes={type}&recursive=true&sortBy={sortBy}&limit={limit}&fields={MusicFields}{extra}", ct)).Items;

    public async Task<List<BaseItem>> GetMusicArtistsAsync(string parentId, CancellationToken ct = default) =>
        (await GetAsync<ItemsResult>($"/Artists/AlbumArtists?parentId={parentId}&userId={UserId}&sortBy=SortName&fields=PrimaryImageAspectRatio,Genres", ct)).Items;

    public async Task<List<BaseItem>> GetInstantMixAsync(string itemId, int limit = 50, CancellationToken ct = default) =>
        (await GetAsync<ItemsResult>($"/Items/{itemId}/InstantMix?userId={UserId}&limit={limit}&fields={MusicFields}", ct)).Items;

    public Task<LyricsDto> GetLyricsAsync(string itemId, CancellationToken ct = default) => GetAsync<LyricsDto>($"/Audio/{itemId}/Lyrics", ct);

    /// <summary>Original audio file as stream (mpv plays every format, so the server never transcodes).</summary>
    public string AudioStreamUrl(string itemId) => $"{BaseUrl}/Audio/{itemId}/stream?static=true&api_key={Token}";

    public string DownloadPath(string itemId) => $"/Items/{itemId}/Download?api_key={Token}";

    public string TranscodedDownloadPath(string itemId, string mediaSourceId, int maxHeight, long bitrate) =>
        $"/Videos/{itemId}/stream.mkv?mediaSourceId={mediaSourceId}&static=false&videoCodec=h264&audioCodec=aac&maxHeight={maxHeight}&videoBitRate={bitrate}&audioBitRate=192000&audioChannels=2&deviceId={_deviceId}&api_key={Token}";

    public string SubtitleUrl(string itemId, string mediaSourceId, int index, string format) =>
        $"{BaseUrl}/Videos/{itemId}/{mediaSourceId}/Subtitles/{index}/0/Stream.{format}?api_key={Token}";

    // ---------------------------------------------------------------- images

    public string ImageUrl(string itemId, string type = "Primary", string? tag = null, int? maxHeight = null, int? maxWidth = null, int index = 0)
    {
        var sb = new StringBuilder($"{BaseUrl}/Items/{itemId}/Images/{type}");
        if (type == "Backdrop") sb.Append('/').Append(index);
        sb.Append("?quality=90");
        if (tag != null) sb.Append("&tag=").Append(tag);
        if (maxHeight != null) sb.Append("&fillHeight=").Append(maxHeight);
        if (maxWidth != null) sb.Append("&fillWidth=").Append(maxWidth);
        return sb.ToString();
    }

    public string UserImageUrl(string userId, string? tag) => $"{BaseUrl}/Users/{userId}/Images/Primary?quality=90&fillHeight=128{(tag != null ? "&tag=" + tag : "")}";

    // ---------------------------------------------------------------- admin

    public Task RefreshLibraryAsync() => PostAsync("/Library/Refresh");
    public Task<List<SessionInfo>> GetSessionsAsync(CancellationToken ct = default) => GetAsync<List<SessionInfo>>("/Sessions?activeWithinSeconds=960", ct);

    // ---------------------------------------------------------------- Flimmer Companion plugin

    public async Task<FlimmerInfo?> GetFlimmerInfoAsync(CancellationToken ct = default)
    {
        try { return await GetAsync<FlimmerInfo>("/Flimmer/Info", ct); }
        catch { return null; }
    }

    public Task<string> GetFlimmerUserSettingsAsync(CancellationToken ct = default) => GetStringAsync("/Flimmer/UserSettings", ct);
    public Task SaveFlimmerUserSettingsAsync(JsonNode settings, CancellationToken ct = default) => PostAsync("/Flimmer/UserSettings", settings, ct);
    public Task<List<FlimmerTrailer>> GetTrailersAsync(string itemId, CancellationToken ct = default) => GetAsync<List<FlimmerTrailer>>($"/Flimmer/Trailers/{itemId}", ct);
    public Task<List<FlimmerCalendarEntry>> GetCalendarAsync(DateTime start, DateTime end, CancellationToken ct = default) =>
        GetAsync<List<FlimmerCalendarEntry>>($"/Flimmer/Calendar?start={start:yyyy-MM-dd}&end={end:yyyy-MM-dd}", ct);
    public Task<FlimmerPublicImage> GetPublicImageAsync(string itemId, CancellationToken ct = default) => GetAsync<FlimmerPublicImage>($"/Flimmer/PublicImage/{itemId}", ct);
    public Task<FlimmerStats> GetStatsAsync(CancellationToken ct = default) => GetAsync<FlimmerStats>("/Flimmer/Stats", ct);
    public Task PostOfflinePlaybackAsync(object sessions, CancellationToken ct = default) => PostAsync("/Flimmer/OfflinePlayback", sessions, ct);

    public void Dispose() => _http.Dispose();

    private sealed class ResponseStream : Stream
    {
        private readonly HttpResponseMessage _res;
        private readonly Stream _inner;
        public ResponseStream(HttpResponseMessage res, Stream inner) { _res = res; _inner = inner; }
        public long? Length2 => _res.Content.Headers.ContentLength;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _res.Content.Headers.ContentLength ?? -1;
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => _inner.ReadAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) { _inner.Dispose(); _res.Dispose(); }
            base.Dispose(disposing);
        }
    }
}

public static class DeviceProfiles
{
    /// <summary>mpv plays nearly everything, so direct play is allowed for all containers/codecs; transcoding falls back to HLS h264/hevc.</summary>
    public static object Mpv(long maxBitrate) => new
    {
        Name = Branding.AppName + " (mpv)",
        MaxStreamingBitrate = maxBitrate,
        MaxStaticBitrate = 1_000_000_000,
        MusicStreamingTranscodingBitrate = 320_000,
        DirectPlayProfiles = new object[]
        {
            new { Type = "Video" },
            new { Type = "Audio" },
        },
        TranscodingProfiles = new object[]
        {
            new { Container = "ts", Type = "Video", VideoCodec = "hevc,h264", AudioCodec = "aac,ac3,eac3,opus,flac", Protocol = "hls", Context = "Streaming", MaxAudioChannels = "8", BreakOnNonKeyFrames = true, CopyTimestamps = false },
            new { Container = "mp3", Type = "Audio", AudioCodec = "mp3", Protocol = "http", Context = "Streaming" },
        },
        ContainerProfiles = Array.Empty<object>(),
        CodecProfiles = Array.Empty<object>(),
        SubtitleProfiles = new object[]
        {
            new { Format = "ass", Method = "Embed" }, new { Format = "ssa", Method = "Embed" }, new { Format = "srt", Method = "Embed" },
            new { Format = "subrip", Method = "Embed" }, new { Format = "pgssub", Method = "Embed" }, new { Format = "dvdsub", Method = "Embed" },
            new { Format = "vtt", Method = "Embed" }, new { Format = "dvbsub", Method = "Embed" },
            new { Format = "ass", Method = "External" }, new { Format = "ssa", Method = "External" }, new { Format = "srt", Method = "External" },
            new { Format = "vtt", Method = "External" }, new { Format = "sub", Method = "External" },
        },
    };
}
