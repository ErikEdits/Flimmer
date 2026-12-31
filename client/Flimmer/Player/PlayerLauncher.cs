using System.IO;
using System.Windows;
using Flimmer.Core;

namespace Flimmer.Player;

/// <summary>One entry of the play queue with everything the player needs.</summary>
public sealed class PlayEntry
{
    public BaseItem Item { get; set; } = new();
    public string Url { get; set; } = "";
    public bool IsLocal { get; set; }
    public bool IsTranscode { get; set; }
    public string? MediaSourceId { get; set; }
    public string? PlaySessionId { get; set; }
    public string? LiveStreamId { get; set; }
    public bool IsLive { get; set; }
    public MediaSource? Source { get; set; }
    public List<(string url, string? title, string? lang)> ExternalSubs { get; } = new();
}

public static class PlayerLauncher
{
    /// <summary>Version chosen on the details page for the next start.</summary>
    public static string? PreferredMediaSourceId { get; set; }

    private static PlayerView? _current;

    public static PlayerView? Current => _current;

    /// <summary>SyncPlay sets this for the next start: one item, the group controls it.</summary>
    public static bool NextIsSync { get; set; }

    // A start asks the server for the episode list first; on a slow line that takes seconds and people click again.
    // Every finished start used to open a new player and close the previous one, so the buffer began at zero
    // several times. Now a repeated click on the same title is ignored and of different titles the last one wins.
    private static int _startGen;
    private static string? _startingId;
    private static DateTime _startingSince;

    public static async Task PlayAsync(BaseItem item, bool fromStart = false, long? startTicks = null)
    {
        var sync = NextIsSync;
        NextIsSync = false;
        if (!Mpv.IsAvailable())
        {
            Dialogs.Error(Loc.T("Player.NoMpv"));
            return;
        }
        if (!sync && _startingId == item.Id && (DateTime.UtcNow - _startingSince).TotalSeconds < 30)
        {
            Log.Info($"play: {item.Name} is already starting, click ignored");
            return;
        }
        var gen = ++_startGen;
        _startingId = item.Id;
        _startingSince = DateTime.UtcNow;
        try { await StartAsync(item, fromStart, startTicks, sync, gen); }
        finally { if (gen == _startGen) _startingId = null; }
    }

    private static async Task StartAsync(BaseItem item, bool fromStart, long? startTicks, bool sync, int gen)
    {
        bool Superseded()
        {
            if (gen == _startGen) return false;
            Log.Info($"play: start of {item.Name} replaced by a newer one");
            return true;
        }
        var api = AppState.Api;
        var online = AppState.IsOnline && api != null;

        // Series/season: start with the next episode
        if (item.Type is "Series" or "Season")
        {
            if (!online) return;
            var seriesId = item.IsSeries ? item.Id : item.SeriesId!;
            item = (await api!.GetNextUpAsync(1, seriesId)).FirstOrDefault() ?? (await api.GetEpisodesAsync(seriesId)).First();
            if (Superseded()) return;
        }

        // Queue: the rest of the series after this episode
        var queue = new List<BaseItem> { item };
        if (item.IsEpisode && item.SeriesId != null)
        {
            List<BaseItem> eps;
            if (online)
            {
                try { eps = await api!.GetEpisodesAsync(item.SeriesId); }
                catch { eps = new() { item }; }
                if (Superseded()) return;
            }
            else
            {
                eps = OfflineStore.AllDownloads().Where(d => d.Item.SeriesId == item.SeriesId && d.FileAvailable).Select(d => d.Item)
                    .OrderBy(e => e.ParentIndexNumber).ThenBy(e => e.IndexNumber).ToList();
            }
            eps = eps.Where(e => e.LocationType != "Virtual").ToList();
            var idx = eps.FindIndex(e => e.Id == item.Id);
            if (idx >= 0) queue = eps.Skip(idx).ToList();
        }

        long start;
        if (startTicks != null) start = startTicks.Value;
        else if (fromStart) start = 0;
        else
        {
            // local offline progress wins if it is newer
            var full = item;
            OfflineStore.Overlay(full);
            start = full.UserData is { Played: false } ud ? ud.PlaybackPositionTicks : 0;
        }

        if (Superseded()) return;
        if (sync) queue = new List<BaseItem> { item };
        else if (SyncPlay.InGroup && online)
        {
            // in a watch-together group, starting something starts it for everyone
            await SyncPlay.StartAsync(queue, 0, start);
            return;
        }
        if (!sync && Flimmer.Core.Cast.CastSession.Device != null && item.Type != "TvChannel")
        {
            // "play on a device": the TV plays, Flimmer is the remote
            _current?.Close();
            MusicPlayer.Pause();
            await Flimmer.Core.Cast.CastSession.PlayAsync(queue, 0, start);
            return;
        }
        _current?.Close();
        MusicPlayer.Pause(); // one thing at a time: a video pauses the music
        var view = new PlayerView(queue, start, sync);
        _current = view;
        view.Closed += () => { if (_current == view) _current = null; };
        ((MainWindow)Application.Current.MainWindow).ShowPlayer(view);
    }

    /// <summary>Resolves how to play an item: downloaded file first, else direct play, else transcode.</summary>
    public static async Task<PlayEntry> ResolveAsync(BaseItem item, int? audioIndex = null, int? subIndex = null, long? maxBitrate = null)
    {
        var local = OfflineStore.Playable(item.Id);
        if (local != null)
        {
            var e = new PlayEntry { Item = local.Item, Url = local.FilePath, IsLocal = true, MediaSourceId = local.MediaSourceId, Source = local.Item.MediaSources.FirstOrDefault() };
            foreach (var s in local.Subtitles.Where(s => File.Exists(s.Path)))
                e.ExternalSubs.Add((s.Path, s.Title, s.Language));
            // keep fresher data (user data) when online
            if (AppState.IsOnline && AppState.Api != null)
            {
                try { e.Item = await AppState.Api.GetItemAsync(item.Id); }
                catch { }
            }
            return e;
        }

        var api = AppState.Api ?? throw new InvalidOperationException();
        if (!AppState.IsOnline) throw new ApiException(Loc.T("Player.NotOffline"));
        var prefs = AppState.Prefs;
        var full = item.MediaSources.Count > 0 && item.Chapters.Count > 0 ? item : await api.GetItemAsync(item.Id);
        var msId = PreferredMediaSourceId;
        PreferredMediaSourceId = null;
        var info = await api.GetPlaybackInfoAsync(item.Id, maxBitrate ?? prefs.MaxStreamingBitrate, prefs.PreferDirectPlay, audioIndex, subIndex, msId);
        if (info.ErrorCode != null) throw new ApiException(Loc.T("Player.Error") + " " + info.ErrorCode);
        var src = info.MediaSources.FirstOrDefault(m => m.Id == msId) ?? info.MediaSources.First();
        var entry = new PlayEntry
        {
            Item = full, MediaSourceId = src.Id, PlaySessionId = info.PlaySessionId, Source = src,
            LiveStreamId = src.LiveStreamId, IsLive = item.Type == "TvChannel" || src.IsInfiniteStream,
        };
        if (src.SupportsDirectPlay || src.SupportsDirectStream || src.TranscodingUrl == null)
        {
            entry.Url = api.DirectStreamUrl(item.Id, src.Id) + (info.PlaySessionId != null ? $"&playSessionId={info.PlaySessionId}" : "")
                + (src.LiveStreamId != null ? $"&liveStreamId={src.LiveStreamId}" : "");
            // a file of known size: load it over several connections (live TV has no end, it stays on one)
            if (!entry.IsLive && src.LiveStreamId == null) entry.Url = StreamBooster.Wrap(entry.Url);
        }
        else
        {
            entry.Url = api.WithToken(api.AbsoluteUrl(src.TranscodingUrl));
            entry.IsTranscode = true;
        }
        // External subtitle files (not inside the video container)
        foreach (var s in src.MediaStreams.Where(s => s.Type == "Subtitle" && s.IsExternal))
        {
            var url = s.DeliveryUrl != null ? api.WithToken(api.AbsoluteUrl(s.DeliveryUrl))
                : api.SubtitleUrl(item.Id, src.Id, s.Index, (s.Codec ?? "srt").ToLowerInvariant() is "ass" or "ssa" ? "ass" : "srt");
            entry.ExternalSubs.Add((url, s.DisplayTitle, s.Language));
        }
        return entry;
    }
}
