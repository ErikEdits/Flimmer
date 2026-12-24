using Flimmer.Core;

namespace Flimmer.Player;

/// <summary>Lets SyncPlay steer the video player in the main window.</summary>
public sealed class PlayerSyncTarget : ISyncTarget
{
    private static PlayerView? P => PlayerLauncher.Current is { SyncControlled: true } p ? p : null;

    public string? ItemId => P?.ItemId;
    public double Position => P?.PositionSeconds ?? 0;
    public bool Paused => P?.IsPaused ?? true;
    public bool Ready => P?.IsReady ?? false;

    public async Task LoadAsync(BaseItem item, long startTicks)
    {
        if (P is { } p && p.ItemId == item.Id)
        {
            p.SyncSetPaused(true);
            p.SyncSeek(startTicks / (double)TimeSpan.TicksPerSecond);
            return;
        }
        PlayerLauncher.NextIsSync = true;
        await PlayerLauncher.PlayAsync(item, startTicks: startTicks);
    }

    public void SetPaused(bool paused) => P?.SyncSetPaused(paused);
    public void SeekTo(double seconds) => P?.SyncSeek(seconds);
    public void Stop() => P?.Close();
}
