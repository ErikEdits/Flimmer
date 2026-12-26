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
    private static readonly Dictionary<string, (string? Image, string? Title, string? Sub)> PosterCache = new();
    // latest-wins queue: Discord allows about 5 updates per 20 s, so only the newest state is sent
    private static Dictionary<string, object?>? _pending;
    private static bool _hasPending, _pumping;
    private static DateTime _lastSent = DateTime.MinValue;

    /// <summary>Opens the Discord connection early (at app start), so the first status shows at once.</summary>
    public static void Warmup()
    {
        if (!AppState.Prefs.DiscordPresence || ClientId == null) return;
        _ = Task.Run(async () =>
        {
            await Gate.WaitAsync();
            try { await EnsureConnectedAsync(); }
            catch { }
            finally { Gate.Release(); }
        });
    }

    public static string? ClientId =>
        AppState.Plugin?.DiscordClientId is { Length: > 0 } id ? id
        : AppState.Device.DiscordClientId is { Length: > 0 } own ? own : null;

    public static async Task SetWatchingAsync(BaseItem item, double positionSec, double durationSec, bool paused)
    {
        if (!AppState.Prefs.DiscordPresence || ClientId == null) return;
        string title = item.IsEpisode ? item.SeriesName ?? item.Name : item.Name;
        string state = item.IsEpisode ? $"{item.EpisodeLabel} · {item.Name}" : item.ProductionYear?.ToString() ?? "";
        string? image = null;
        if (PosterCache.TryGetValue(item.Id, out var cached))
        {
            image = cached.Image;
            if (!string.IsNullOrEmpty(cached.Title)) title = cached.Title!;
            if (!string.IsNullOrEmpty(cached.Sub)) state = cached.Sub!;
        }
        else if (AppState.IsOnline && AppState.HasPlugin("publicImage"))
        {
            // send the status now with the Flimmer logo, the poster follows as soon as the server answers
            var id = item.Id;
            _ = Task.Run(async () =>
            {
                try
                {
                    var pi = await AppState.Api!.GetPublicImageAsync(id);
                    PosterCache[id] = (pi.PosterUrl, pi.Title, pi.Subtitle);
                }
                catch { PosterCache[id] = (null, null, null); }
                PosterReady?.Invoke();
            });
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
        if (!paused && durationSec > positionSec)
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
        if (!paused && durationSec > positionSec)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            activity["timestamps"] = new Dictionary<string, long> { ["start"] = now - (long)positionSec, ["end"] = now + (long)(durationSec - positionSec) };
        }
        await SendActivityAsync(activity);
    }

    public static Task ClearAsync() => ClientId == null ? Task.CompletedTask : SendActivityAsync(null);

    /// <summary>Raised when a poster lookup finished; the player sends its status again.</summary>
    public static event Action? PosterReady;

    private static string Trim(string s) => s.Length <= 2 ? s + "  " : s.Length > 120 ? s[..120] : s;

    private static Task SendActivityAsync(Dictionary<string, object?>? activity)
    {
        lock (PosterCache)
        {
            _pending = activity;
            _hasPending = true;
            if (_pumping) return Task.CompletedTask;
            _pumping = true;
        }
        return Task.Run(PumpAsync);
    }

    private static async Task PumpAsync()
    {
        while (true)
        {
            Dictionary<string, object?>? next;
            lock (PosterCache)
            {
                if (!_hasPending) { _pumping = false; return; }
                next = _pending;
                _hasPending = false;
            }
            var wait = TimeSpan.FromSeconds(4) - (DateTime.UtcNow - _lastSent);
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait);
                lock (PosterCache) { if (_hasPending) { next = _pending; _hasPending = false; } }
            }
            await SendNowAsync(next);
            _lastSent = DateTime.UtcNow;
        }
    }

    /// <summary>Test profiles (FLIMMER_HOME) only log the status, so a test run never changes the real Discord status.</summary>
    private static bool LogOnly => Environment.GetEnvironmentVariable("FLIMMER_HOME") != null
        && Environment.GetEnvironmentVariable("FLIMMER_DISCORD_REAL") != "1";

    private static async Task SendNowAsync(Dictionary<string, object?>? activity)
    {
        if (LogOnly)
        {
            Log.Info(activity == null ? "discord (test, not sent): clear"
                : $"discord (test, not sent): type={activity["type"]} details={activity["details"]} state={activity["state"]}");
            return;
        }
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
