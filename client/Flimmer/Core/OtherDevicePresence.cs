namespace Flimmer.Core;

/// <summary>
/// Discord status for playback in other Jellyfin apps of the same account (Jellyfin in the browser, TV, phone).
/// A browser cannot reach Discord on the PC, so Flimmer (also in the background, in the tray) asks the server
/// every few seconds what the account plays and shows it. Flimmer's own playback has priority.
/// </summary>
public static class OtherDevicePresence
{
    private static Task? _loop;
    private static bool _shown;
    private static string? _lastKey;
    private static double _lastPos;
    private static DateTime _lastAt;
    private static bool _resend;

    /// <summary>What is shown right now, for tests ("" = nothing).</summary>
    public static string Status { get; private set; } = "";

    public static void Start()
    {
        if (_loop is { IsCompleted: false }) return;
        DiscordRpc.PosterReady += () => _resend = true;
        _loop = Task.Run(LoopAsync);
    }

    private static async Task LoopAsync()
    {
        while (true)
        {
            var playing = false;
            try { playing = await TickAsync(); }
            catch (Exception ex) { Log.Warn("other device presence: " + ex.Message); }
            await Task.Delay(TimeSpan.FromSeconds(playing ? 8 : 15));
        }
    }

    private static bool OwnPlayback => Player.PlayerLauncher.Current != null || Player.MusicPlayer.IsActive;

    private static async Task<bool> TickAsync()
    {
        var api = AppState.Api;
        var user = AppState.User;
        if (api == null || user == null || !AppState.IsOnline
            || !AppState.Prefs.DiscordPresence || !AppState.Prefs.DiscordOtherDevices || DiscordRpc.ClientId == null)
        {
            await HideAsync();
            return false;
        }
        if (OwnPlayback)
        {
            // Flimmer's own player shows its status and clears it when it stops
            _shown = false;
            _lastKey = null;
            Status = "";
            return false;
        }

        var sessions = await api.GetSessionsAsync();
        var me = Norm(user.Id);
        var now = DateTime.UtcNow;
        var s = sessions
            .Where(x => x.NowPlayingItem != null && Norm(x.UserId) == me && x.DeviceId != api.DeviceId)
            // a browser tab closed without "stop" stays in the list for a while: old check-ins are ignored
            .Where(x => x.LastPlaybackCheckIn is not { } c || c.Year < 2000 || now - c.ToUniversalTime() < TimeSpan.FromMinutes(x.PlayState?.IsPaused == true ? 30 : 3))
            .OrderByDescending(x => x.LastPlaybackCheckIn ?? x.LastActivityDate ?? DateTime.MinValue)
            .FirstOrDefault();
        if (s == null || OwnPlayback)
        {
            await HideAsync();
            return false;
        }

        var item = s.NowPlayingItem!;
        var pos = (s.PlayState?.PositionTicks ?? 0) / 10_000_000.0;
        var dur = (item.RunTimeTicks ?? 0) / 10_000_000.0;
        var paused = s.PlayState?.IsPaused == true;
        var key = item.Id + (paused ? "|p" : "|r");
        // only send when something changed: other title, pause/play, or a jump (the server position
        // only moves every ~10 s, so small differences are normal)
        var expected = paused ? _lastPos : _lastPos + (now - _lastAt).TotalSeconds;
        var changed = key != _lastKey || Math.Abs(pos - expected) > 15 || _resend || !_shown;
        if (!changed) return true;

        _resend = false;
        _lastKey = key;
        _lastPos = pos;
        _lastAt = now;
        _shown = true;
        var title = item.IsEpisode ? $"{item.SeriesName} {item.EpisodeLabel} · {item.Name}" : item.Name;
        Status = $"{s.Client} on {s.DeviceName}: {title} at {pos:0}s{(paused ? " (paused)" : "")}";
        Log.Info("other device presence: " + Status);
        if (item.Type == "Audio") await DiscordRpc.SetListeningAsync(item, pos, dur, paused);
        else await DiscordRpc.SetWatchingAsync(item, pos, dur, paused);
        return true;
    }

    private static async Task HideAsync()
    {
        if (!_shown) return;
        _shown = false;
        _lastKey = null;
        Status = "";
        Log.Info("other device presence: nothing playing");
        if (!OwnPlayback) await DiscordRpc.ClearAsync();
    }

    private static string Norm(string? id) => (id ?? "").Replace("-", "").ToLowerInvariant();
}
