namespace Flimmer.Core;

public sealed class SyncConflict
{
    public string ItemId { get; init; } = "";
    public string Title { get; init; } = "";
    public LocalProgress Local { get; init; } = new();
    public UserItemData Server { get; init; } = new();
    public long? RunTimeTicks { get; init; }
}

/// <summary>Sends progress, watched marks, favourites/ratings and offline sessions to the server once it is reachable again.</summary>
public static class SyncService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>UI hook for the "ask" conflict mode. Returns true to keep the local (offline) state.</summary>
    public static Func<SyncConflict, Task<bool>>? AskConflict { get; set; }

    public static event Action<int>? Synced; // number of synced changes

    public static async Task SyncAsync()
    {
        var api = AppState.Api;
        if (api == null || !AppState.IsOnline) return;
        if (!await Gate.WaitAsync(0)) return;
        var count = 0;
        try
        {
            // 1. playback progress
            List<KeyValuePair<string, LocalProgress>> dirty;
            lock (OfflineStore.Data) dirty = OfflineStore.Data.Progress.Where(p => p.Value.Dirty).ToList();
            foreach (var (itemId, local) in dirty)
            {
                var title = Title(itemId);
                try
                {
                    var server = await api.GetUserDataAsync(itemId);
                    var keepLocal = true;
                    var serverNewer = server.LastPlayedDate is DateTime sp && sp.ToUniversalTime() > local.LastPlayedUtc;
                    var differs = server.Played != local.Played || Math.Abs(server.PlaybackPositionTicks - local.PositionTicks) > TimeSpan.TicksPerSecond * 30;
                    if (serverNewer && differs)
                    {
                        if (AppState.Device.ConflictMode == "ask" && AskConflict != null)
                        {
                            keepLocal = await AskConflict(new SyncConflict
                            {
                                ItemId = itemId, Title = title, Local = local, Server = server,
                                RunTimeTicks = OfflineStore.Get(itemId)?.Item.RunTimeTicks,
                            });
                        }
                        else
                        {
                            // further progress wins (watched counts as furthest)
                            keepLocal = local.Played || (!server.Played && local.PositionTicks > server.PlaybackPositionTicks);
                        }
                    }
                    if (keepLocal)
                    {
                        await api.UpdateUserDataAsync(itemId, local.PositionTicks, local.Played, local.LastPlayedUtc);
                        OfflineStore.AddLog(string.Format(Loc.T("Sync.Progress"), title, Fmt(local)));
                    }
                    else
                    {
                        OfflineStore.AddLog(string.Format(Loc.T("Sync.KeptServer"), title));
                    }
                    OfflineStore.Mutate(d => { if (d.Progress.TryGetValue(itemId, out var p)) p.Dirty = false; }, notify: false);
                    count++;
                }
                catch (ApiException ex) when (ex.Status == System.Net.HttpStatusCode.NotFound)
                {
                    OfflineStore.Mutate(d => d.Progress.Remove(itemId), notify: false);
                    OfflineStore.AddLog(string.Format(Loc.T("Sync.Gone"), title), true);
                }
                catch (Exception ex)
                {
                    OfflineStore.AddLog($"{title}: {ex.Message}", true);
                    return; // probably offline again; retry later
                }
            }

            // 2. favourites / ratings changed offline
            List<KeyValuePair<string, PendingUserData>> pending;
            lock (OfflineStore.Data) pending = OfflineStore.Data.PendingUserData.ToList();
            foreach (var (itemId, p) in pending)
            {
                try
                {
                    if (p.IsFavorite is bool fav) await api.SetFavoriteAsync(itemId, fav);
                    if (p.Rating != null || p.ClearRating) await api.SetRatingAsync(itemId, p.ClearRating ? null : p.Rating);
                    OfflineStore.Mutate(d => d.PendingUserData.Remove(itemId), notify: false);
                    OfflineStore.AddLog(string.Format(Loc.T("Sync.UserData"), Title(itemId)));
                    count++;
                }
                catch (Exception ex)
                {
                    OfflineStore.AddLog($"{Title(itemId)}: {ex.Message}", true);
                    return;
                }
            }

            // 3. offline sessions -> plugin (activity log + stats)
            List<OfflineSession> sessions;
            lock (OfflineStore.Data) sessions = OfflineStore.Data.Sessions.ToList();
            if (sessions.Count > 0)
            {
                if (AppState.HasPlugin("offlinePlayback"))
                {
                    try
                    {
                        await api.PostOfflinePlaybackAsync(sessions.Select(s => new
                        {
                            itemId = s.ItemId, startedUtc = s.StartedUtc, endedUtc = s.EndedUtc,
                            watchedTicks = s.WatchedTicks, positionTicks = s.PositionTicks, played = s.Played,
                        }).ToList());
                        OfflineStore.Mutate(d => d.Sessions.RemoveAll(s => sessions.Contains(s)), notify: false);
                        OfflineStore.AddLog(string.Format(Loc.T("Sync.Sessions"), sessions.Count));
                        count += sessions.Count;
                    }
                    catch (Exception ex) { OfflineStore.AddLog("Sessions: " + ex.Message, true); }
                }
                else
                {
                    // without the plugin there is nowhere to send them; keep only the progress (already done)
                    OfflineStore.Mutate(d => d.Sessions.Clear(), notify: false);
                }
            }
        }
        finally
        {
            OfflineStore.Save();
            Gate.Release();
            if (count > 0) Synced?.Invoke(count);
        }
    }

    private static string Title(string itemId)
    {
        var i = OfflineStore.Get(itemId)?.Item;
        if (i == null) return itemId[..Math.Min(8, itemId.Length)];
        return i.IsEpisode ? $"{i.SeriesName} {i.EpisodeLabel}" : i.Name;
    }

    private static string Fmt(LocalProgress p) => p.Played ? Loc.T("Common.Watched") : TimeSpan.FromTicks(p.PositionTicks).ToString(@"h\:mm\:ss");
}
