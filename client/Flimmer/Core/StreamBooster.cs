using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Flimmer.Core;

/// <summary>
/// Loads one video over several connections at once. mpv reads from this small HTTP server on 127.0.0.1;
/// the server fetches the file from Jellyfin in parts, several parts at the same time, and hands the bytes
/// to mpv in order. The part mpv is reading streams through while it arrives, so starting is not slower.
/// A part takes about 3 s on one connection (256 KB on a slow line, up to 4 MB on a fast one), and a jump
/// (mpv reads the index at the end of an MKV, the user seeks) starts a new part exactly at the new position.
/// Why: on a shared line every connection gets about the same share. A downloader with 10 connections left
/// one-connection streaming about a tenth of the line; with 4 connections Flimmer gets about four times as much.
/// A connection that drops or hangs is asked again for the missing rest; mpv's connection stays open meanwhile.
/// Every URL carries a random key and an id (the Jellyfin URL with its token never leaves Flimmer).
/// </summary>
public static class StreamBooster
{
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(10);  // no byte for this long: ask again
    private static readonly TimeSpan IdleDrop = TimeSpan.FromSeconds(30);      // nobody reads: forget the parts

    private static readonly object Gate = new();
    private static TcpListener? _listener;
    private static readonly string Key = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
    private static readonly Dictionary<string, string> Urls = new();
    private static readonly Dictionary<string, Source> Sources = new();
    private static HttpClient? _http;
    private static bool _httpInsecure;

    public static int Port { get; private set; }

    /// <summary>Connections per video (setting, 1 = off).</summary>
    public static int Connections => Math.Clamp(AppState.Prefs.StreamConnections, 1, 8);

    /// <summary>Parts of all videos being fetched right now (for the buffer line in the log).</summary>
    public static int ActiveConnections
    {
        get { lock (Sources) return Sources.Values.Sum(s => s.Fetching); }
    }

    /// <summary>Local URL for mpv that loads <paramref name="url"/> over several connections, or the URL itself when switched off.</summary>
    public static string Wrap(string url)
    {
        if (Connections <= 1 || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return url;
        try { EnsureStarted(); }
        catch (Exception ex) { Log.Warn("parallel stream: " + ex.Message); return url; }
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..16].ToLowerInvariant();
        lock (Urls) Urls[id] = url;
        return $"http://127.0.0.1:{Port}/{Key}/{id}";
    }

    public static bool IsWrapped(string url) => _listener != null && url.StartsWith($"http://127.0.0.1:{Port}/{Key}/");

    // ------------------------------------------------------------ test hooks (self test)

    /// <summary>Self test: smaller parts, so a 4 MB test file is many parts.</summary>
    internal static int? TestChunkSize { get; set; }

    /// <summary>Most parts fetched at the same time so far.</summary>
    internal static int MaxParallelSeen;

    /// <summary>The Jellyfin URL behind a local one.</summary>
    internal static string? UpstreamOf(string local)
    {
        if (!IsWrapped(local)) return null;
        lock (Urls) return Urls.TryGetValue(local[(local.LastIndexOf('/') + 1)..], out var u) ? u : null;
    }

    /// <summary>Forgets all videos (their parts), e.g. before a test with another part size.</summary>
    internal static void Reset()
    {
        List<Source> all;
        lock (Sources) all = Sources.Values.ToList();
        foreach (var s in all) s.Kill();
    }

    private static void EnsureStarted()
    {
        lock (Gate)
        {
            if (_listener != null) return;
            var l = new TcpListener(IPAddress.Loopback, 0); // only this PC (no firewall question)
            l.Start();
            _listener = l;
            Port = ((IPEndPoint)l.LocalEndpoint).Port;
            Log.Info($"parallel stream on port {Port}");
            _ = Task.Run(AcceptLoopAsync);
            _ = Task.Run(ReaperAsync);
        }
    }

    private static HttpClient Http()
    {
        var insecure = AppState.Api?.AllowInvalidCert == true;
        lock (Gate)
        {
            if (_http != null && _httpInsecure == insecure) return _http;
            var h = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.None,
                ConnectTimeout = TimeSpan.FromSeconds(8),
                MaxConnectionsPerServer = 32,
                PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            };
            if (insecure) h.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
            _http = new HttpClient(h) { Timeout = Timeout.InfiniteTimeSpan };
            _httpInsecure = insecure;
            return _http;
        }
    }

    private static void AddAuth(HttpRequestMessage req, string url)
    {
        var api = AppState.Api;
        if (api != null && url.StartsWith(api.BaseUrl, StringComparison.OrdinalIgnoreCase))
            req.Headers.TryAddWithoutValidation("Authorization", api.AuthHeader);
        req.Headers.TryAddWithoutValidation("User-Agent", $"Flimmer/{JellyfinApi.ClientVersion}");
    }

    // ------------------------------------------------------------ mpv side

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
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var l in lines.Skip(1))
                {
                    var i = l.IndexOf(':');
                    if (i > 0) headers[l[..i].Trim()] = l[(i + 1)..].Trim();
                }
                var prefix = "/" + Key + "/";
                string? url = null;
                var id = first[1].StartsWith(prefix) ? first[1][prefix.Length..].Split('?')[0] : "";
                if (id.Length > 0) lock (Urls) Urls.TryGetValue(id, out url);
                bool ok;
                if (first[0] is not ("GET" or "HEAD") || url == null) ok = await SimpleAsync(stream, 404, "Not Found");
                else ok = await ServeAsync(stream, id, url, headers, first[0] == "HEAD");
                if (!ok || headers.TryGetValue("Connection", out var conn) && conn.Equals("close", StringComparison.OrdinalIgnoreCase)) return;
            }
        }
        catch (IOException) { }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { Log.Warn("parallel stream: " + ex.Message); }
    }

    private static async Task<string?> ReadHeadAsync(NetworkStream s)
    {
        var buf = new List<byte>(512);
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

    private static Source GetSource(string id, string url)
    {
        lock (Sources)
        {
            if (!Sources.TryGetValue(id, out var src) || src.Dead)
            {
                Sources[id] = src = new Source(id, url);
                Log.Info($"parallel stream: {Connections} connections for a new video");
            }
            return src;
        }
    }

    private static async Task<bool> ServeAsync(NetworkStream s, string id, string url, Dictionary<string, string> headers, bool headOnly)
    {
        long from = 0;
        long? to = null, suffix = null;
        var partial = false;
        if (headers.TryGetValue("Range", out var range) && range.StartsWith("bytes="))
        {
            var r = range[6..].Split(',')[0].Split('-');
            if (r[0].Length > 0)
            {
                from = long.Parse(r[0]);
                if (r.Length > 1 && r[1].Length > 0) to = long.Parse(r[1]);
            }
            else if (r.Length > 1 && r[1].Length > 0) suffix = long.Parse(r[1]);
            partial = true;
        }

        var src = GetSource(id, url);
        var ses = src.Open(suffix != null ? 0 : from);
        try
        {
            // the first part brings the file size along
            await src.Info.WaitAsync(TimeSpan.FromSeconds(90));
            if (src.NoRanges)
            {
                src.Close(ses);
                return await PassThroughAsync(s, url, headers, headOnly);
            }
            if (src.ErrorStatus is { } code)
            {
                src.Kill();
                return await SimpleAsync(s, code, code == 404 ? "Not Found" : "Error");
            }
            var total = src.Total;
            if (total < 0) return await SimpleAsync(s, 503, "Service Unavailable"); // dropped meanwhile: mpv asks again
            if (suffix != null) from = Math.Max(0, total - suffix.Value);
            var end = Math.Min(to ?? total - 1, total - 1);
            if (from >= total)
            {
                await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{total}\r\nContent-Length: 0\r\n\r\n"));
                return true;
            }
            var h = new StringBuilder(partial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
            h.Append($"Content-Type: {src.ContentType}\r\nAccept-Ranges: bytes\r\nContent-Length: {end - from + 1}\r\n");
            if (partial) h.Append($"Content-Range: bytes {from}-{end}/{total}\r\n");
            h.Append("\r\n");
            await s.WriteAsync(Encoding.ASCII.GetBytes(h.ToString()));
            if (headOnly) return true;

            var pos = from;
            while (pos <= end)
            {
                var (chunk, filled) = await src.WaitDataAsync(ses, pos);
                var off = (int)(pos - chunk.Start);
                var n = (int)Math.Min(filled - off, end - pos + 1);
                await s.WriteAsync(chunk.Data.AsMemory(off, n));
                pos += n;
            }
            return true;
        }
        finally { src.Close(ses); }
    }

    /// <summary>The server sends no parts (no Range support): forward the answer as it is, over one connection.</summary>
    private static async Task<bool> PassThroughAsync(NetworkStream s, string url, Dictionary<string, string> headers, bool headOnly)
    {
        using var req = new HttpRequestMessage(headOnly ? HttpMethod.Head : HttpMethod.Get, url);
        AddAuth(req, url);
        if (headers.TryGetValue("Range", out var range)) req.Headers.TryAddWithoutValidation("Range", range);
        using var res = await Http().SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        var h = new StringBuilder($"HTTP/1.1 {(int)res.StatusCode} {res.ReasonPhrase}\r\n");
        h.Append($"Content-Type: {res.Content.Headers.ContentType?.ToString() ?? "application/octet-stream"}\r\n");
        var len = res.Content.Headers.ContentLength;
        if (len != null) h.Append($"Content-Length: {len}\r\n");
        if (res.Content.Headers.ContentRange is { } cr) h.Append($"Content-Range: {cr}\r\n");
        if (len == null && !headOnly) h.Append("Connection: close\r\n");
        h.Append("\r\n");
        await s.WriteAsync(Encoding.ASCII.GetBytes(h.ToString()));
        if (headOnly) return true;
        await using var body = await res.Content.ReadAsStreamAsync();
        await body.CopyToAsync(s, 1 << 16);
        return len != null;
    }

    private static async Task ReaperAsync()
    {
        while (true)
        {
            await Task.Delay(5000);
            List<Source> idle;
            lock (Sources) idle = Sources.Values.Where(x => x.IdleFor > IdleDrop).ToList();
            foreach (var x in idle) x.Kill();
        }
    }

    // ------------------------------------------------------------ server side

    private sealed class Chunk
    {
        public readonly long Start;
        public int Length;          // can shrink: end of the file, or a reader jumped further into it (the rest gets its own part)
        public readonly byte[] Data;
        public int Filled;          // bytes received so far; Data[i] is the file's byte Start + i for every i < Filled
        public bool Fetching;
        public int Readers;
        public CancellationTokenSource? Cts;
        private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Chunk(long start, int length)
        {
            Start = start;
            Length = length;
            Data = GC.AllocateUninitializedArray<byte>(length);
        }

        public long End => Start + Length;
        public bool Done => Volatile.Read(ref Filled) >= Length;
        public Task Changed => Volatile.Read(ref _changed).Task;

        public void Signal() =>
            Interlocked.Exchange(ref _changed, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    }

    private sealed class Session
    {
        public long Pos;
        public Chunk? Reading;
    }

    private sealed class Source
    {
        private const int MinPart = 256 << 10, MaxPart = 4 << 20, FirstPart = 512 << 10;
        private const double SecondsPerPart = 3;          // a part takes about this long on one connection
        private const long KeepBehindBytes = 8L << 20;    // parts kept behind the reading position (small jumps back)

        private readonly string _id, _url;
        private readonly object _lock = new();
        private readonly List<Chunk> _chunks = new();
        private readonly List<Session> _sessions = new();
        private readonly TaskCompletionSource _info = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _cts = new();
        private DateTime _idleSince = DateTime.UtcNow;
        private bool _dead;
        private long _bytes;
        private int _retries, _fetching, _parts;
        private double _rate; // bytes/s of one connection (smoothed), 0 = not measured yet

        public long Total = -1;
        public string ContentType = "application/octet-stream";
        public bool NoRanges;
        public int? ErrorStatus;
        public bool Dead { get { lock (_lock) return _dead; } }
        public Task Info => _info.Task;
        public int Fetching { get { lock (_lock) return _fetching; } }

        public TimeSpan IdleFor { get { lock (_lock) return _sessions.Count > 0 ? TimeSpan.Zero : DateTime.UtcNow - _idleSince; } }

        private static int Window => Math.Max(4, Connections * 2); // parts fetched ahead of the reading position

        public Source(string id, string url)
        {
            _id = id;
            _url = url;
        }

        public Session Open(long pos)
        {
            lock (_lock)
            {
                var s = new Session { Pos = pos };
                _sessions.Add(s);
                Pump();
                return s;
            }
        }

        public void Close(Session s)
        {
            lock (_lock)
            {
                if (!_sessions.Remove(s)) return;
                if (s.Reading != null) s.Reading.Readers--;
                s.Reading = null;
                if (_sessions.Count == 0) _idleSince = DateTime.UtcNow;
                Pump();
            }
        }

        /// <summary>Stops everything for this video and forgets its parts.</summary>
        public void Kill()
        {
            lock (Sources)
                if (Sources.TryGetValue(_id, out var cur) && cur == this) Sources.Remove(_id);
            lock (_lock)
            {
                if (_dead) return;
                _dead = true;
                _chunks.Clear();
            }
            _cts.Cancel();
            _info.TrySetResult();
            if (_bytes > 0)
                Log.Info($"parallel stream: {_bytes / 1048576.0:0.0} MB in {_parts} parts over up to {Connections} connections, " +
                         $"{_rate / 1024:0} KB/s per connection, {_retries} parts asked again");
        }

        /// <summary>Waits until the byte at <paramref name="pos"/> has arrived; returns its part and how much of it is there.</summary>
        public async Task<(Chunk, int)> WaitDataAsync(Session ses, long pos)
        {
            while (true)
            {
                Chunk ch;
                Task changed;
                lock (_lock)
                {
                    if (_dead) throw new OperationCanceledException();
                    ses.Pos = pos;
                    ch = Head(pos);
                    if (ses.Reading != ch)
                    {
                        if (ses.Reading != null) ses.Reading.Readers--;
                        ch.Readers++;
                        ses.Reading = ch;
                    }
                    Pump();
                    changed = ch.Changed;
                }
                var filled = Volatile.Read(ref ch.Filled);
                if (filled > pos - ch.Start) return (ch, filled);
                await changed.WaitAsync(_cts.Token);
            }
        }

        private int NextSize()
        {
            if (TestChunkSize is { } t) return t;
            if (_rate <= 0) return FirstPart;
            var s = (int)Math.Clamp(_rate * SecondsPerPart, MinPart, MaxPart);
            return s / 65536 * 65536;
        }

        private Chunk? Find(long pos) => _chunks.FirstOrDefault(c => c.Start <= pos && pos < c.End);

        /// <summary>New part from <paramref name="start"/>, up to the next existing part, the part size or the end of the file.</summary>
        private Chunk Create(long start)
        {
            long len = NextSize();
            foreach (var c in _chunks)
                if (c.Start > start) len = Math.Min(len, c.Start - start);
            if (Total >= 0) len = Math.Min(len, Total - start);
            var ch = new Chunk(start, (int)Math.Max(0, len));
            _chunks.Add(ch);
            return ch;
        }

        /// <summary>The part a reader at <paramref name="pos"/> waits for. If the existing part is still loading far before
        /// that position (e.g. mpv jumped to the end of the file), it ends here and a new part starts exactly at the position.</summary>
        private Chunk Head(long pos)
        {
            var ch = Find(pos);
            if (ch == null) return Create(pos);
            var gap = pos - (ch.Start + Volatile.Read(ref ch.Filled));
            var rate = _rate > 0 ? _rate : 64 * 1024;
            if (gap > 64 * 1024 && gap / rate > 1.0)
            {
                ch.Length = (int)(pos - ch.Start);
                ch.Signal();
                return Create(pos);
            }
            return ch;
        }

        /// <summary>Starts the parts the readers need next, stops parts nobody needs (after a jump), forgets old parts. Under _lock.</summary>
        private void Pump()
        {
            if (_dead || NoRanges || ErrorStatus != null) return;
            var order = new List<Chunk>();
            foreach (var s in _sessions)
            {
                if (Total >= 0 && s.Pos >= Total) continue;
                var c = Head(s.Pos);
                if (!order.Contains(c)) order.Add(c);
                if (Total < 0) continue; // until the size is known only the first part (it brings the size along)
                for (var k = 1; k < Window && c.End < Total; k++)
                {
                    c = Find(c.End) ?? Create(c.End);
                    if (!order.Contains(c)) order.Add(c);
                }
            }
            if (_sessions.Count > 0)
            {
                // cancelled on the thread pool: Cancel() may run the fetch's ending right away, which takes this lock again
                foreach (var ch in _chunks)
                    if (ch.Fetching && ch.Readers == 0 && !order.Contains(ch) && ch.Cts is { } stop)
                        ThreadPool.QueueUserWorkItem(_ => { try { stop.Cancel(); } catch (ObjectDisposedException) { } });
                _chunks.RemoveAll(ch => !ch.Fetching && ch.Readers == 0 && !order.Contains(ch)
                                        && (ch.Length == 0 || !_sessions.Any(s => ch.End > s.Pos - KeepBehindBytes && ch.Start <= s.Pos)));
            }
            foreach (var ch in order)
            {
                if (_fetching >= Connections) break;
                if (ch.Done || ch.Fetching) continue;
                Start(ch);
            }
        }

        private void Start(Chunk ch)
        {
            ch.Fetching = true;
            _fetching++;
            _parts++;
            if (_fetching > MaxParallelSeen) MaxParallelSeen = _fetching;
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            ch.Cts = cts;
            _ = Task.Run(async () =>
            {
                try { await FetchAsync(ch, cts.Token); }
                catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn("parallel stream part: " + ex.Message); }
                finally
                {
                    lock (_lock)
                    {
                        ch.Fetching = false;
                        _fetching--;
                        ch.Cts = null;
                        Pump();
                    }
                    cts.Dispose();
                    ch.Signal();
                }
            });
        }

        private void Measured(long bytes, double seconds)
        {
            if (bytes < 32 * 1024 || seconds < 0.2) return;
            var r = bytes / seconds;
            lock (_lock) _rate = _rate <= 0 ? r : _rate * 0.7 + r * 0.3;
        }

        private async Task FetchAsync(Chunk ch, CancellationToken ct)
        {
            var delay = 500;
            while (!ct.IsCancellationRequested && !ch.Done)
            {
                var before = ch.Filled;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, _url);
                    AddAuth(req, _url);
                    req.Headers.Range = new RangeHeaderValue(ch.Start + ch.Filled, ch.Start + ch.Length - 1);
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    stall.CancelAfter(StallTimeout);
                    using var res = await Http().SendAsync(req, HttpCompletionOption.ResponseHeadersRead, stall.Token);
                    if (res.StatusCode != HttpStatusCode.PartialContent || res.Content.Headers.ContentRange?.Length is not { } total)
                    {
                        if (Total < 0)
                        {
                            // first answer: no parts possible (or an error) – decide once, for this video
                            if (res.StatusCode == HttpStatusCode.OK) NoRanges = true;
                            else ErrorStatus = (int)res.StatusCode;
                            Log.Info($"parallel stream: server answered {(int)res.StatusCode} to a part request" + (NoRanges ? ", one connection" : ""));
                            _info.TrySetResult();
                            return;
                        }
                        throw new HttpRequestException($"answer {(int)res.StatusCode}");
                    }
                    if (Total < 0)
                    {
                        lock (_lock)
                        {
                            Total = total;
                            ContentType = res.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
                        }
                        _info.TrySetResult();
                    }
                    // a part made before the size was known may reach past the end of the file
                    lock (_lock)
                    {
                        if (ch.End > total) ch.Length = (int)Math.Max(0, total - ch.Start);
                        Pump();
                    }
                    await using var body = await res.Content.ReadAsStreamAsync(stall.Token);
                    while (true)
                    {
                        var want = ch.Length - ch.Filled;
                        if (want <= 0) break;
                        stall.CancelAfter(StallTimeout);
                        var n = await body.ReadAsync(ch.Data.AsMemory(ch.Filled, want), stall.Token);
                        if (n <= 0) break; // connection ended early: the rest is asked for again
                        Volatile.Write(ref ch.Filled, ch.Filled + n);
                        Interlocked.Add(ref _bytes, n);
                        ch.Signal();
                        delay = 500;
                    }
                    Measured(ch.Filled - before, clock.Elapsed.TotalSeconds);
                    if (ch.Done) return;
                    throw new IOException("connection ended early");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    if (ch.Done) return; // the part got shorter meanwhile
                    var n = Interlocked.Increment(ref _retries);
                    if (n <= 5 || n % 50 == 0)
                        Log.Warn($"parallel stream: part at {ch.Start / 1048576.0:0.0} MB {(ex is OperationCanceledException ? "hung (no data for 10 s)" : ex.Message)} after {(ch.Filled - before) / 1024} KB – asking again ({n})");
                    try { await Task.Delay(ch.Filled > before ? 100 : delay, ct); }
                    catch (OperationCanceledException) { return; }
                    if (ch.Filled == before) delay = Math.Min(delay * 2, 5000);
                }
            }
        }
    }
}
