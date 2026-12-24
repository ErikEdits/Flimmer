using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Flimmer.Core;

/// <summary>
/// Discord Rich Presence over the local Discord IPC pipe ("Watching ..." with title and poster).
/// Needs a Discord application id (set by the server admin in the Flimmer Companion plugin, or in the client settings).
/// </summary>
public static class DiscordRpc
{
    private static NamedPipeClientStream? _pipe;
    private static string? _clientId;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static string? ClientId =>
        AppState.Plugin?.DiscordClientId is { Length: > 0 } id ? id
        : AppState.Device.DiscordClientId is { Length: > 0 } own ? own : null;

    public static async Task SetWatchingAsync(BaseItem item, double positionSec, double durationSec, bool paused)
    {
        if (!AppState.Prefs.DiscordPresence || ClientId == null) return;
        string title = item.IsEpisode ? item.SeriesName ?? item.Name : item.Name;
        string state = item.IsEpisode ? $"{item.EpisodeLabel} · {item.Name}" : item.ProductionYear?.ToString() ?? "";
        string? image = null;
        if (AppState.IsOnline && AppState.HasPlugin("publicImage"))
        {
            try
            {
                var pi = await AppState.Api!.GetPublicImageAsync(item.Id);
                image = pi.PosterUrl;
                if (!string.IsNullOrEmpty(pi.Title)) title = pi.Title!;
                if (!string.IsNullOrEmpty(pi.Subtitle)) state = pi.Subtitle!;
            }
            catch { }
        }
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var activity = new Dictionary<string, object?>
        {
            ["type"] = 3, // Watching
            ["details"] = Trim(title),
            ["state"] = Trim(paused ? Loc.T("Discord.Paused") + " · " + state : state),
            ["assets"] = new Dictionary<string, object?>
            {
                ["large_image"] = image ?? "flimmer",
                ["large_text"] = Trim(title),
            },
        };
        if (!paused && durationSec > 0)
        {
            activity["timestamps"] = new Dictionary<string, long>
            {
                ["start"] = now - (long)positionSec,
                ["end"] = now + (long)(durationSec - positionSec),
            };
        }
        await SendActivityAsync(activity);
    }

    /// <summary>"Listening to" status for music (Discord cannot reach the server, so the Flimmer logo is shown).</summary>
    public static async Task SetListeningAsync(BaseItem item, double positionSec, double durationSec, bool paused)
    {
        if (!AppState.Prefs.DiscordPresence || ClientId == null) return;
        var artist = string.Join(", ", item.Artists ?? new());
        var activity = new Dictionary<string, object?>
        {
            ["type"] = 2, // Listening
            ["details"] = Trim(item.Name),
            ["state"] = Trim(paused ? Loc.T("Discord.Paused") + " · " + artist : artist.Length > 0 ? artist : item.Album ?? "Flimmer"),
            ["assets"] = new Dictionary<string, object?> { ["large_image"] = "flimmer", ["large_text"] = Trim(item.Album ?? item.Name) },
        };
        if (!paused && durationSec > 0)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            activity["timestamps"] = new Dictionary<string, long> { ["start"] = now - (long)positionSec, ["end"] = now + (long)(durationSec - positionSec) };
        }
        await SendActivityAsync(activity);
    }

    public static Task ClearAsync() => ClientId == null ? Task.CompletedTask : SendActivityAsync(null);

    private static string Trim(string s) => s.Length <= 2 ? s + "  " : s.Length > 120 ? s[..120] : s;

    private static async Task SendActivityAsync(Dictionary<string, object?>? activity)
    {
        await Gate.WaitAsync();
        try
        {
            if (!await EnsureConnectedAsync()) return;
            var payload = new
            {
                cmd = "SET_ACTIVITY",
                args = new { pid = Environment.ProcessId, activity },
                nonce = Guid.NewGuid().ToString(),
            };
            await WriteFrameAsync(1, JsonSerializer.Serialize(payload));
            await ReadFrameAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("Discord RPC: " + ex.Message);
            _pipe?.Dispose();
            _pipe = null;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<bool> EnsureConnectedAsync()
    {
        if (_pipe is { IsConnected: true } && _clientId == ClientId) return true;
        _pipe?.Dispose();
        _pipe = null;
        for (var i = 0; i < 10; i++)
        {
            var p = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await p.ConnectAsync(300);
                _pipe = p;
                _clientId = ClientId;
                await WriteFrameAsync(0, JsonSerializer.Serialize(new { v = 1, client_id = _clientId }));
                await ReadFrameAsync();
                return true;
            }
            catch
            {
                p.Dispose();
            }
        }
        return false; // Discord not running
    }

    private static async Task WriteFrameAsync(int op, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var frame = new byte[8 + body.Length];
        BitConverter.GetBytes(op).CopyTo(frame, 0);
        BitConverter.GetBytes(body.Length).CopyTo(frame, 4);
        body.CopyTo(frame, 8);
        await _pipe!.WriteAsync(frame);
        await _pipe.FlushAsync();
    }

    private static async Task<string> ReadFrameAsync()
    {
        var header = new byte[8];
        using var cts = new CancellationTokenSource(3000);
        await _pipe!.ReadExactlyAsync(header, cts.Token);
        var len = BitConverter.ToInt32(header, 4);
        var body = new byte[len];
        await _pipe.ReadExactlyAsync(body, cts.Token);
        return Encoding.UTF8.GetString(body);
    }
}
