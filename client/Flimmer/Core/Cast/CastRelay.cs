using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Flimmer.Core.Cast;

/// <summary>
/// Small HTTP server in Flimmer that the TV / Chromecast fetches the video from.
/// It forwards to the Jellyfin server (so it also works when the server is only reachable from this PC, e.g. over a VPN)
/// and serves downloaded files. Every URL carries a random key, so other devices in the network cannot use it.
/// </summary>
public static class CastRelay
{
    private static TcpListener? _listener;
    private static readonly string Key = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
    private static readonly Dictionary<string, string> Files = new();
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.None })
    { Timeout = Timeout.InfiniteTimeSpan };

    public static int Port { get; private set; }
    public static int Requests { get; private set; }

    private static void EnsureStarted()
    {
        if (_listener != null) return;
        // tests bind to 127.0.0.1 only (no firewall question)
        var bind = Environment.GetEnvironmentVariable("FLIMMER_CAST_BIND") is { Length: > 0 } b ? IPAddress.Parse(b) : IPAddress.Any;
        var l = new TcpListener(bind, 0);
        l.Start();
        _listener = l;
        Port = ((IPEndPoint)l.LocalEndpoint).Port;
        Log.Info($"cast relay on port {Port}");
        _ = Task.Run(AcceptLoopAsync);
    }

    /// <summary>The address of this PC as the device sees it (the interface that routes to it).</summary>
    public static string LocalAddressFor(string deviceHost)
    {
        if (Environment.GetEnvironmentVariable("FLIMMER_CAST_BIND") is { Length: > 0 } b) return b;
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect(deviceHost, 9);
            return ((IPEndPoint)s.LocalEndPoint!).Address.ToString();
        }
        catch { return Dns.GetHostName(); }
    }

    /// <summary>URL for a path on the Jellyfin server ("/Videos/…"), as reachable by the device.</summary>
    public static string ServerUrl(string deviceHost, string pathAndQuery)
    {
        EnsureStarted();
        return $"http://{LocalAddressFor(deviceHost)}:{Port}/{Key}/s{(pathAndQuery.StartsWith('/') ? "" : "/")}{pathAndQuery}";
    }

    /// <summary>URL for a downloaded file.</summary>
    public static string FileUrl(string deviceHost, string path)
    {
        EnsureStarted();
        var id = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(path)))[..16].ToLowerInvariant();
        lock (Files) Files[id] = path;
        return $"http://{LocalAddressFor(deviceHost)}:{Port}/{Key}/f/{id}{Path.GetExtension(path)}";
    }

    public static string ContentType(string pathOrContainer)
    {
        var ext = pathOrContainer.Contains('.') ? Path.GetExtension(pathOrContainer.Split('?')[0]).TrimStart('.') : pathOrContainer;
        return ext.ToLowerInvariant() switch
        {
            "mp4" or "m4v" or "mov" => "video/mp4",
            "mkv" or "matroska" => "video/x-matroska",
            "webm" => "video/webm",
            "avi" => "video/x-msvideo",
            "ts" or "mpegts" or "m2ts" => "video/mp2t",
            "m3u8" => "application/x-mpegURL",
            "mp3" => "audio/mpeg",
            "flac" => "audio/flac",
            "m4a" or "aac" => "audio/mp4",
            "ogg" or "oga" or "opus" => "audio/ogg",
            "wav" => "audio/wav",
            "jpg" or "jpeg" => "image/jpeg",
            "png" => "image/png",
            _ => "application/octet-stream",
        };
    }

    private static async Task AcceptLoopAsync()
    {
        while (_listener != null)
        {
            TcpClient c;
            try { c = await _listener.AcceptTcpClientAsync(); }
            catch { return; }
            _ = Task.Run(() => HandleAsync(c));
        }
    }

    private static async Task HandleAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            client.NoDelay = true;
            var stream = client.GetStream();
            while (true) // keep-alive
            {
                var head = await ReadHeadAsync(stream);
                if (head == null) return;
                var lines = head.Split("\r\n");
                var first = lines[0].Split(' ');
                if (first.Length < 2) return;
                var method = first[0];
                var target = first[1];
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var l in lines.Skip(1))
                {
                    var i = l.IndexOf(':');
                    if (i > 0) headers[l[..i].Trim()] = l[(i + 1)..].Trim();
                }
                Requests++;
                bool ok;
                if (method is not ("GET" or "HEAD") || !target.StartsWith("/" + Key + "/"))
                    ok = await SimpleAsync(stream, 404, "Not Found");
                else if (target.StartsWith($"/{Key}/f/"))
                    ok = await ServeFileAsync(stream, target, headers, method == "HEAD");
                else if (target.StartsWith($"/{Key}/s/"))
                    ok = await ProxyAsync(stream, target[(Key.Length + 3)..], headers, method == "HEAD");
                else ok = await SimpleAsync(stream, 404, "Not Found");
                if (!ok || headers.TryGetValue("Connection", out var conn) && conn.Equals("close", StringComparison.OrdinalIgnoreCase)) return;
            }
        }
        catch (IOException) { }
        catch (Exception ex) { Log.Warn("cast relay: " + ex.Message); }
    }

    private static async Task<string?> ReadHeadAsync(NetworkStream s)
    {
        var buf = new List<byte>(1024);
        var one = new byte[1];
        while (buf.Count < 32768)
        {
            var n = await s.ReadAsync(one);
            if (n == 0) return null;
            buf.Add(one[0]);
            var c = buf.Count;
            if (c >= 4 && buf[c - 4] == '\r' && buf[c - 3] == '\n' && buf[c - 2] == '\r' && buf[c - 1] == '\n')
                return Encoding.ASCII.GetString(buf.ToArray(), 0, c - 4);
        }
        return null;
    }

    private static async Task<bool> SimpleAsync(NetworkStream s, int code, string text)
    {
        var body = Encoding.UTF8.GetBytes(text);
        await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {text}\r\nContent-Length: {body.Length}\r\nContent-Type: text/plain\r\n\r\n"));
        await s.WriteAsync(body);
        return true;
    }

    private static string DlnaHeaders(string contentType) =>
        "transferMode.dlna.org: Streaming\r\ncontentFeatures.dlna.org: DLNA.ORG_OP=01;DLNA.ORG_CI=0;DLNA.ORG_FLAGS=01700000000000000000000000000000\r\n" +
        "Access-Control-Allow-Origin: *\r\n";

    private static async Task<bool> ServeFileAsync(NetworkStream s, string target, Dictionary<string, string> headers, bool headOnly)
    {
        var id = Path.GetFileNameWithoutExtension(target.Split('?')[0]);
        string? path;
        lock (Files) Files.TryGetValue(id, out path);
        if (path == null || !File.Exists(path)) return await SimpleAsync(s, 404, "Not Found");
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, true);
        long len = fs.Length, from = 0, to = len - 1;
        var partial = false;
        if (headers.TryGetValue("Range", out var range) && range.StartsWith("bytes="))
        {
            var r = range[6..].Split(',')[0].Split('-');
            if (r[0].Length > 0) { from = long.Parse(r[0]); if (r.Length > 1 && r[1].Length > 0) to = Math.Min(long.Parse(r[1]), len - 1); }
            else if (r.Length > 1 && r[1].Length > 0) from = Math.Max(0, len - long.Parse(r[1]));
            partial = true;
            if (from >= len)
            {
                await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{len}\r\nContent-Length: 0\r\n\r\n"));
                return true;
            }
        }
        var ct = ContentType(path);
        var h = new StringBuilder();
        h.Append(partial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
        h.Append($"Content-Type: {ct}\r\nAccept-Ranges: bytes\r\nContent-Length: {to - from + 1}\r\n");
        if (partial) h.Append($"Content-Range: bytes {from}-{to}/{len}\r\n");
        h.Append(DlnaHeaders(ct)).Append("\r\n");
        await s.WriteAsync(Encoding.ASCII.GetBytes(h.ToString()));
        if (headOnly) return true;
        fs.Position = from;
        var left = to - from + 1;
        var buf = new byte[1 << 16];
        while (left > 0)
        {
            var n = await fs.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left)));
            if (n <= 0) break;
            await s.WriteAsync(buf.AsMemory(0, n));
            left -= n;
        }
        return true;
    }

    private static readonly string[] AllowedPrefixes = { "/Videos/", "/Audio/", "/Items/", "/LiveTv/", "/videos/", "/audio/" };

    private static async Task<bool> ProxyAsync(NetworkStream s, string pathAndQuery, Dictionary<string, string> headers, bool headOnly)
    {
        var api = AppState.Api;
        if (api == null || !AllowedPrefixes.Any(pathAndQuery.StartsWith)) return await SimpleAsync(s, 404, "Not Found");
        using var req = new HttpRequestMessage(headOnly ? HttpMethod.Head : HttpMethod.Get, api.BaseUrl + pathAndQuery);
        req.Headers.TryAddWithoutValidation("Authorization", api.AuthHeader);
        if (headers.TryGetValue("Range", out var range)) req.Headers.TryAddWithoutValidation("Range", range);
        using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        var h = new StringBuilder($"HTTP/1.1 {(int)res.StatusCode} {res.ReasonPhrase}\r\n");
        var ct = res.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
        // Jellyfin answers "application/octet-stream" for some direct streams; give the device a real type
        if (ct.StartsWith("application/octet-stream")) ct = ContentType(pathAndQuery);
        h.Append($"Content-Type: {ct}\r\n");
        var len = res.Content.Headers.ContentLength;
        if (len != null) h.Append($"Content-Length: {len}\r\n");
        if (res.Content.Headers.ContentRange is { } cr) h.Append($"Content-Range: {cr}\r\n");
        if (res.Headers.AcceptRanges.Count > 0 || res.Content.Headers.ContentRange != null) h.Append("Accept-Ranges: bytes\r\n");
        if (len == null && !headOnly) h.Append("Connection: close\r\n");
        h.Append(DlnaHeaders(ct)).Append("\r\n");
        await s.WriteAsync(Encoding.ASCII.GetBytes(h.ToString()));
        if (headOnly) return true;
        await using var body = await res.Content.ReadAsStreamAsync();
        await body.CopyToAsync(s, 1 << 16);
        return len != null; // unknown length: the connection ends the body
    }
}
