using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Flimmer.Core.Cast;

public enum CastState { Idle, Loading, Playing, Paused, Buffering, Ended }

public sealed record CastStatus(CastState State, double Position, double Duration, int? Volume);

/// <summary>Controls one device.</summary>
public interface ICastPlayer : IDisposable
{
    Task LoadAsync(string url, string contentType, string title, string? subtitle, string? imageUrl, double startSeconds, bool isVideo);
    Task PlayAsync();
    Task PauseAsync();
    Task SeekAsync(double seconds);
    Task StopAsync();
    Task SetVolumeAsync(int percent);
    Task<CastStatus> GetStatusAsync();
}

// ============================================================ DLNA / UPnP AVTransport

public sealed class DlnaPlayer : ICastPlayer
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private readonly CastDevice _d;
    private double _lastDuration;
    private int? _volume;
    private DateTime _volumeAt = DateTime.MinValue;

    public DlnaPlayer(CastDevice d) => _d = d;

    private async Task<string> SoapAsync(string url, string service, string action, string args)
    {
        var body = "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                   "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>" +
                   $"<u:{action} xmlns:u=\"urn:schemas-upnp-org:service:{service}:1\">{args}</u:{action}></s:Body></s:Envelope>";
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8) };
        req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/xml") { CharSet = "utf-8" };
        req.Headers.TryAddWithoutValidation("SOAPAction", $"\"urn:schemas-upnp-org:service:{service}:1#{action}\"");
        using var res = await Http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
        {
            var err = Regex.Match(text, "<errorDescription>(.*?)</errorDescription>").Groups[1].Value;
            throw new InvalidOperationException($"{_d.Name}: {action} {(int)res.StatusCode} {err}".Trim());
        }
        return text;
    }

    private Task<string> AvAsync(string action, string args = "") => SoapAsync(_d.AvTransportUrl!, "AVTransport", action, "<InstanceID>0</InstanceID>" + args);

    private static string Esc(string s) => SecurityElement.Escape(s) ?? "";

    private static string Hms(double sec)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, sec));
        return $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
    }

    private static double ParseHms(string? s)
    {
        if (string.IsNullOrEmpty(s) || s == "NOT_IMPLEMENTED") return 0;
        var p = s.Split(':');
        if (p.Length != 3) return 0;
        return int.Parse(p[0]) * 3600 + int.Parse(p[1]) * 60 + double.Parse(p[2], CultureInfo.InvariantCulture);
    }

    public async Task LoadAsync(string url, string contentType, string title, string? subtitle, string? imageUrl, double startSeconds, bool isVideo)
    {
        var cls = isVideo ? "object.item.videoItem" : "object.item.audioItem.musicTrack";
        var didl = "<DIDL-Lite xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" " +
                   "xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\"><item id=\"0\" parentID=\"-1\" restricted=\"1\">" +
                   $"<dc:title>{Esc(title)}</dc:title><upnp:class>{cls}</upnp:class>" +
                   (imageUrl != null ? $"<upnp:albumArtURI>{Esc(imageUrl)}</upnp:albumArtURI>" : "") +
                   $"<res protocolInfo=\"http-get:*:{contentType}:DLNA.ORG_OP=01;DLNA.ORG_CI=0\">{Esc(url)}</res></item></DIDL-Lite>";
        try { await AvAsync("Stop"); } catch { } // some TVs refuse a new URI while playing
        await AvAsync("SetAVTransportURI", $"<CurrentURI>{Esc(url)}</CurrentURI><CurrentURIMetaData>{Esc(didl)}</CurrentURIMetaData>");
        await AvAsync("Play", "<Speed>1</Speed>");
        if (startSeconds > 1)
        {
            // the TV must have opened the file before it can seek
            for (var i = 0; i < 20; i++)
            {
                await Task.Delay(500);
                var st = await GetStatusAsync();
                if (st.State is CastState.Playing or CastState.Paused) break;
            }
            try { await SeekAsync(startSeconds); } catch (Exception ex) { Log.Warn("dlna start seek: " + ex.Message); }
        }
    }

    public Task PlayAsync() => AvAsync("Play", "<Speed>1</Speed>");
    public Task PauseAsync() => AvAsync("Pause");
    public Task SeekAsync(double seconds) => AvAsync("Seek", $"<Unit>REL_TIME</Unit><Target>{Hms(seconds)}</Target>");
    public Task StopAsync() => AvAsync("Stop");

    public async Task SetVolumeAsync(int percent)
    {
        if (_d.RenderingUrl == null) return;
        await SoapAsync(_d.RenderingUrl, "RenderingControl", "SetVolume",
            $"<InstanceID>0</InstanceID><Channel>Master</Channel><DesiredVolume>{Math.Clamp(percent, 0, 100)}</DesiredVolume>");
        _volume = percent;
    }

    public async Task<CastStatus> GetStatusAsync()
    {
        var t = await AvAsync("GetTransportInfo");
        var state = Regex.Match(t, "<CurrentTransportState>(.*?)</CurrentTransportState>").Groups[1].Value;
        var p = await AvAsync("GetPositionInfo");
        var pos = ParseHms(Regex.Match(p, "<RelTime>(.*?)</RelTime>").Groups[1].Value);
        var dur = ParseHms(Regex.Match(p, "<TrackDuration>(.*?)</TrackDuration>").Groups[1].Value);
        if (dur > 0) _lastDuration = dur;
        if (_d.RenderingUrl != null && (DateTime.UtcNow - _volumeAt).TotalSeconds > 5)
        {
            _volumeAt = DateTime.UtcNow;
            try
            {
                var v = await SoapAsync(_d.RenderingUrl, "RenderingControl", "GetVolume", "<InstanceID>0</InstanceID><Channel>Master</Channel>");
                if (int.TryParse(Regex.Match(v, "<CurrentVolume>(\\d+)</CurrentVolume>").Groups[1].Value, out var cv)) _volume = cv;
            }
            catch { _volumeAt = DateTime.UtcNow.AddMinutes(5); } // TV without volume reading
        }
        var s = state switch
        {
            "PLAYING" => CastState.Playing,
            "PAUSED_PLAYBACK" or "PAUSED_RECORDING" => CastState.Paused,
            "TRANSITIONING" => CastState.Buffering,
            "STOPPED" => CastState.Idle,
            _ => CastState.Idle,
        };
        return new CastStatus(s, pos, dur > 0 ? dur : _lastDuration, _volume);
    }

    public void Dispose() { }
}

// ============================================================ Chromecast (CASTV2 over TLS, Default Media Receiver)

public sealed class ChromecastPlayer : ICastPlayer
{
    private const string AppId = "CC1AD845"; // Google's default media receiver
    private const string NsConnection = "urn:x-cast:com.google.cast.tp.connection";
    private const string NsHeartbeat = "urn:x-cast:com.google.cast.tp.heartbeat";
    private const string NsReceiver = "urn:x-cast:com.google.cast.receiver";
    private const string NsMedia = "urn:x-cast:com.google.cast.media";

    private readonly CastDevice _d;
    private TcpClient? _tcp;
    private SslStream? _ssl;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private int _requestId;
    private string? _transportId, _sessionId;
    private long? _mediaSessionId;
    private CastStatus _status = new(CastState.Idle, 0, 0, null);
    private DateTime _statusAt = DateTime.UtcNow;
    private readonly Dictionary<int, TaskCompletionSource<JsonElement>> _waiting = new();
    private TaskCompletionSource<JsonElement>? _receiverStatus;

    public ChromecastPlayer(CastDevice d) => _d = d;

    private async Task ConnectAsync()
    {
        if (_ssl != null) return;
        _tcp = new TcpClient();
        await _tcp.ConnectAsync(_d.Host, _d.Port).WaitAsync(TimeSpan.FromSeconds(6));
        // Chromecasts use a self-signed certificate
        _ssl = new SslStream(_tcp.GetStream(), false, (_, _, _, _) => true);
        await _ssl.AuthenticateAsClientAsync(_d.Host).WaitAsync(TimeSpan.FromSeconds(6));
        _ = Task.Run(ReadLoopAsync);
        _ = Task.Run(HeartbeatLoopAsync);
        await SendAsync(NsConnection, "receiver-0", new { type = "CONNECT" });
    }

    private async Task HeartbeatLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await Task.Delay(5000, _cts.Token);
                await SendAsync(NsHeartbeat, "receiver-0", new { type = "PING" });
            }
        }
        catch { }
    }

    private async Task SendAsync(string ns, string destination, object payload)
    {
        var json = JsonSerializer.Serialize(payload);
        var msg = Protobuf.CastMessage("sender-0", destination, ns, json);
        var frame = new byte[4 + msg.Length];
        frame[0] = (byte)(msg.Length >> 24); frame[1] = (byte)(msg.Length >> 16); frame[2] = (byte)(msg.Length >> 8); frame[3] = (byte)msg.Length;
        msg.CopyTo(frame, 4);
        await _write.WaitAsync();
        try { await _ssl!.WriteAsync(frame); await _ssl.FlushAsync(); }
        finally { _write.Release(); }
    }

    private async Task<JsonElement> RequestAsync(string ns, string destination, Dictionary<string, object?> payload, int timeoutMs = 15000)
    {
        var id = Interlocked.Increment(ref _requestId);
        payload["requestId"] = id;
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_waiting) _waiting[id] = tcs;
        await SendAsync(ns, destination, payload);
        try { return await tcs.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs)); }
        finally { lock (_waiting) _waiting.Remove(id); }
    }

    private async Task ReadLoopAsync()
    {
        var head = new byte[4];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await _ssl!.ReadExactlyAsync(head, _cts.Token);
                var len = head[0] << 24 | head[1] << 16 | head[2] << 8 | head[3];
                if (len <= 0 || len > 1 << 20) throw new IOException("bad frame");
                var body = new byte[len];
                await _ssl.ReadExactlyAsync(body, _cts.Token);
                var (ns, source, payload) = Protobuf.ReadCastMessage(body);
                if (payload == null) continue;
                using var doc = JsonDocument.Parse(payload);
                var root = doc.RootElement.Clone();
                var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
                if (ns == NsHeartbeat && type == "PING") { _ = SendAsync(NsHeartbeat, source, new { type = "PONG" }); continue; }
                if (ns == NsConnection && type == "CLOSE" && source == _transportId) { _transportId = null; _mediaSessionId = null; _status = _status with { State = CastState.Idle }; }
                if (type == "RECEIVER_STATUS") _receiverStatus?.TrySetResult(root);
                if (type == "MEDIA_STATUS") OnMediaStatus(root);
                if (root.TryGetProperty("requestId", out var rid) && rid.TryGetInt32(out var r) && r != 0)
                {
                    TaskCompletionSource<JsonElement>? w;
                    lock (_waiting) _waiting.TryGetValue(r, out w);
                    w?.TrySetResult(root);
                }
            }
        }
        catch (Exception ex) when (!_cts.IsCancellationRequested)
        {
            Log.Warn($"chromecast {_d.Name}: {ex.Message}");
            _ssl = null;
            _status = _status with { State = CastState.Idle };
        }
        catch { }
    }

    private void OnMediaStatus(JsonElement root)
    {
        if (!root.TryGetProperty("status", out var arr) || arr.GetArrayLength() == 0)
        {
            if (_mediaSessionId != null) _status = _status with { State = CastState.Ended };
            return;
        }
        var s = arr[0];
        if (s.TryGetProperty("mediaSessionId", out var ms)) _mediaSessionId = ms.GetInt64();
        var player = s.TryGetProperty("playerState", out var ps) ? ps.GetString() : null;
        var idle = s.TryGetProperty("idleReason", out var ir) ? ir.GetString() : null;
        var pos = s.TryGetProperty("currentTime", out var ctime) ? ctime.GetDouble() : _status.Position;
        var dur = s.TryGetProperty("media", out var media) && media.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : _status.Duration;
        int? vol = s.TryGetProperty("volume", out var v) && v.TryGetProperty("level", out var lvl) ? (int)Math.Round(lvl.GetDouble() * 100) : _status.Volume;
        var state = player switch
        {
            "PLAYING" => CastState.Playing,
            "PAUSED" => CastState.Paused,
            "BUFFERING" => CastState.Buffering,
            "IDLE" when idle == "FINISHED" => CastState.Ended,
            _ => CastState.Idle,
        };
        _status = new CastStatus(state, pos, dur, vol);
        _statusAt = DateTime.UtcNow;
    }

    private async Task EnsureAppAsync()
    {
        await ConnectAsync();
        if (_transportId != null) return;
        _receiverStatus = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var status = await RequestAsync(NsReceiver, "receiver-0", new() { ["type"] = "LAUNCH", ["appId"] = AppId }, 30000);
        for (var i = 0; i < 20 && !FindApp(status); i++)
        {
            _receiverStatus = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            status = await _receiverStatus.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        if (_transportId == null) throw new InvalidOperationException($"{_d.Name}: Wiedergabe-App startet nicht");
        await SendAsync(NsConnection, _transportId, new { type = "CONNECT" });
    }

    private bool FindApp(JsonElement status)
    {
        if (!status.TryGetProperty("status", out var st) || !st.TryGetProperty("applications", out var apps)) return false;
        foreach (var a in apps.EnumerateArray())
        {
            if (a.TryGetProperty("appId", out var id) && id.GetString() == AppId && a.TryGetProperty("transportId", out var tid))
            {
                _transportId = tid.GetString();
                _sessionId = a.TryGetProperty("sessionId", out var sid) ? sid.GetString() : null;
                return true;
            }
        }
        return false;
    }

    public async Task LoadAsync(string url, string contentType, string title, string? subtitle, string? imageUrl, double startSeconds, bool isVideo)
    {
        await EnsureAppAsync();
        var metadata = new Dictionary<string, object?>
        {
            ["metadataType"] = isVideo ? 0 : 3,
            ["title"] = title,
            ["subtitle"] = subtitle,
            ["images"] = imageUrl != null ? new[] { new { url = imageUrl } } : Array.Empty<object>(),
        };
        _status = new CastStatus(CastState.Loading, startSeconds, 0, _status.Volume);
        var res = await RequestAsync(NsMedia, _transportId!, new()
        {
            ["type"] = "LOAD",
            ["autoplay"] = true,
            ["currentTime"] = startSeconds,
            ["media"] = new Dictionary<string, object?>
            {
                ["contentId"] = url,
                ["contentUrl"] = url,
                ["contentType"] = contentType,
                ["streamType"] = "BUFFERED",
                ["metadata"] = metadata,
            },
        }, 60000);
        var type = res.TryGetProperty("type", out var t) ? t.GetString() : null;
        if (type is "LOAD_FAILED" or "LOAD_CANCELLED" or "INVALID_REQUEST")
            throw new InvalidOperationException($"{_d.Name}: {type}");
    }

    private async Task MediaAsync(string type, Dictionary<string, object?>? extra = null)
    {
        if (_transportId == null || _mediaSessionId == null) return;
        var p = new Dictionary<string, object?> { ["type"] = type, ["mediaSessionId"] = _mediaSessionId };
        if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
        await RequestAsync(NsMedia, _transportId, p);
    }

    public Task PlayAsync() => MediaAsync("PLAY");
    public Task PauseAsync() => MediaAsync("PAUSE");
    public Task SeekAsync(double seconds) => MediaAsync("SEEK", new() { ["currentTime"] = seconds });

    public async Task StopAsync()
    {
        try { await MediaAsync("STOP"); } catch { }
        if (_sessionId != null)
        {
            try { await RequestAsync(NsReceiver, "receiver-0", new() { ["type"] = "STOP", ["sessionId"] = _sessionId }, 5000); } catch { }
        }
        _transportId = null; _mediaSessionId = null;
    }

    public async Task SetVolumeAsync(int percent)
    {
        await ConnectAsync();
        await RequestAsync(NsReceiver, "receiver-0", new() { ["type"] = "SET_VOLUME", ["volume"] = new { level = Math.Clamp(percent, 0, 100) / 100.0 } });
        _status = _status with { Volume = percent };
    }

    public async Task<CastStatus> GetStatusAsync()
    {
        if (_ssl == null) return _status with { State = _status.State == CastState.Ended ? CastState.Ended : CastState.Idle };
        if (_transportId != null && (DateTime.UtcNow - _statusAt).TotalSeconds > 4)
        {
            try { await RequestAsync(NsMedia, _transportId, new() { ["type"] = "GET_STATUS" }, 5000); } catch { }
        }
        // between status messages the position runs on
        var s = _status;
        if (s.State == CastState.Playing) s = s with { Position = s.Position + (DateTime.UtcNow - _statusAt).TotalSeconds };
        return s;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _ssl?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
    }
}

/// <summary>The few protobuf bits of the CastMessage the cast protocol needs.</summary>
internal static class Protobuf
{
    public static byte[] CastMessage(string source, string destination, string ns, string json)
    {
        var ms = new MemoryStream();
        Varint(ms, (1 << 3) | 0); Varint(ms, 0);         // protocol_version = CASTV2_1_0
        Str(ms, 2, source);
        Str(ms, 3, destination);
        Str(ms, 4, ns);
        Varint(ms, (5 << 3) | 0); Varint(ms, 0);         // payload_type = STRING
        Str(ms, 6, json);
        return ms.ToArray();
    }

    public static (string ns, string source, string? payload) ReadCastMessage(byte[] b)
    {
        int p = 0;
        string ns = "", source = "";
        string? payload = null;
        while (p < b.Length)
        {
            var key = (int)ReadVarint(b, ref p);
            int field = key >> 3, wire = key & 7;
            if (wire == 0) { ReadVarint(b, ref p); continue; }
            if (wire != 2) break;
            var len = (int)ReadVarint(b, ref p);
            var s = Encoding.UTF8.GetString(b, p, len);
            p += len;
            if (field == 2) source = s;
            else if (field == 4) ns = s;
            else if (field == 6) payload = s;
        }
        return (ns, source, payload);
    }

    private static void Str(Stream s, int field, string v)
    {
        var bytes = Encoding.UTF8.GetBytes(v);
        Varint(s, (ulong)((field << 3) | 2));
        Varint(s, (ulong)bytes.Length);
        s.Write(bytes);
    }

    private static void Varint(Stream s, ulong v)
    {
        while (v >= 0x80) { s.WriteByte((byte)(v | 0x80)); v >>= 7; }
        s.WriteByte((byte)v);
    }

    private static void Varint(Stream s, int v) => Varint(s, (ulong)v);

    private static ulong ReadVarint(byte[] b, ref int p)
    {
        ulong v = 0; int shift = 0;
        while (true)
        {
            var c = b[p++];
            v |= (ulong)(c & 0x7F) << shift;
            if ((c & 0x80) == 0) return v;
            shift += 7;
        }
    }
}
