using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Flimmer.Core;

/// <summary>
/// The live connection to the Jellyfin server (/socket). Brings SyncPlay commands, remote-control
/// commands from other apps ("play on Flimmer") and messages. Reconnects by itself while online.
/// </summary>
public static class ServerSocket
{
    private static ClientWebSocket? _ws;
    private static CancellationTokenSource? _cts;
    private static Task? _loop;
    private static readonly SemaphoreSlim SendGate = new(1, 1);

    public static bool Connected => _ws?.State == WebSocketState.Open;

    /// <summary>MessageType, Data (on a thread-pool thread).</summary>
    public static event Action<string, JsonNode?>? Message;
    public static event Action<bool>? ConnectedChanged;

    public static void Start()
    {
        if (_loop is { IsCompleted: false }) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _loop = Task.Run(() => RunAsync(ct));
    }

    public static void Stop()
    {
        _cts?.Cancel();
        try { _ws?.Abort(); } catch { }
        _ws = null;
    }

    private static async Task RunAsync(CancellationToken ct)
    {
        var wait = 2;
        while (!ct.IsCancellationRequested)
        {
            var api = AppState.Api;
            if (api?.Token == null || !AppState.IsOnline)
            {
                await Task.Delay(3000, ct).ContinueWith(_ => { });
                continue;
            }
            try
            {
                using var ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
                // newer servers refuse the token in the address: it goes in the Authorization header
                ws.Options.SetRequestHeader("Authorization", api.AuthHeader);
                var url = api.BaseUrl.Replace("https://", "wss://").Replace("http://", "ws://") + "/socket";
                await ws.ConnectAsync(new Uri(url), ct);
                _ws = ws;
                wait = 2;
                Log.Info("server socket connected");
                ConnectedChanged?.Invoke(true);
                await ReportCapabilitiesAsync(api);
                await ReceiveAsync(ws, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { Log.Warn("server socket: " + ex.Message); }
            finally
            {
                _ws = null;
                ConnectedChanged?.Invoke(false);
            }
            await Task.Delay(TimeSpan.FromSeconds(wait), ct).ContinueWith(_ => { });
            wait = Math.Min(60, wait * 2);
        }
    }

    private static async Task ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buf = new byte[64 * 1024];
        var sb = new StringBuilder();
        Timer? keepAlive = null;
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                sb.Clear();
                WebSocketReceiveResult r;
                do
                {
                    r = await ws.ReceiveAsync(buf, ct);
                    if (r.MessageType == WebSocketMessageType.Close) return;
                    sb.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
                } while (!r.EndOfMessage);
                JsonNode? msg;
                try { msg = JsonNode.Parse(sb.ToString()); }
                catch { continue; }
                var type = (string?)msg?["MessageType"] ?? "";
                var data = msg?["Data"];
                if (type == "ForceKeepAlive")
                {
                    var sec = data?.GetValue<int>() ?? 60;
                    keepAlive?.Dispose();
                    keepAlive = new Timer(_ => _ = SendAsync("KeepAlive"), null, TimeSpan.Zero, TimeSpan.FromSeconds(Math.Max(5, sec / 2)));
                    continue;
                }
                if (type == "KeepAlive") continue;
                try { Message?.Invoke(type, data); }
                catch (Exception ex) { Log.Warn($"socket message {type}: {ex.Message}"); }
            }
        }
        finally { keepAlive?.Dispose(); }
    }

    public static async Task SendAsync(string type, object? data = null)
    {
        var ws = _ws;
        if (ws?.State != WebSocketState.Open) return;
        var json = JsonSerializer.Serialize(new { MessageType = type, Data = data });
        await SendGate.WaitAsync();
        try { await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None); }
        catch (Exception ex) { Log.Warn("socket send: " + ex.Message); }
        finally { SendGate.Release(); }
    }

    /// <summary>Tells the server what this app can do, so other Jellyfin apps can play things on Flimmer and control it.</summary>
    public static async Task ReportCapabilitiesAsync(JellyfinApi api)
    {
        try
        {
            await api.PostAsync("/Sessions/Capabilities/Full", new
            {
                PlayableMediaTypes = new[] { "Audio", "Video" },
                SupportedCommands = new[]
                {
                    "DisplayMessage", "SetVolume", "VolumeUp", "VolumeDown", "Mute", "Unmute", "ToggleMute", "ToggleFullscreen",
                    "SetAudioStreamIndex", "SetSubtitleStreamIndex", "PlayState", "Play", "PlayNext", "PlayMediaSource",
                },
                SupportsMediaControl = true,
                SupportsPersistentIdentifier = true,
            });
        }
        catch (Exception ex) { Log.Warn("capabilities: " + ex.Message); }
    }
}
