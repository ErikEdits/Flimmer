using Windows.Media;
using Windows.Storage;
using Windows.Storage.Streams;
using Flimmer.Player;

namespace Flimmer.Core;

/// <summary>
/// Windows media controls (media keys, the volume flyout and the lock screen) for music and video.
/// The owner ("music" or "video") is whatever played last.
/// </summary>
public static class MediaControls
{
    private static SystemMediaTransportControls? _smtc;
    private static string _owner = "";

    public static void Init(IntPtr hwnd)
    {
        try
        {
            _smtc = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
            _smtc.IsPlayEnabled = _smtc.IsPauseEnabled = _smtc.IsNextEnabled = _smtc.IsPreviousEnabled = _smtc.IsStopEnabled = true;
            _smtc.IsEnabled = false;
            _smtc.ButtonPressed += (_, e) => System.Windows.Application.Current.Dispatcher.BeginInvoke(() => OnButton(e.Button));
            _smtc.PlaybackPositionChangeRequested += (_, e) => System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
            {
                if (_owner == "music") MusicPlayer.Seek(e.RequestedPlaybackPosition.TotalSeconds);
            });
        }
        catch (Exception ex) { Log.Warn("media controls: " + ex.Message); }
    }

    private static void OnButton(SystemMediaTransportControlsButton b)
    {
        var video = PlayerLauncher.Current;
        if (_owner == "video" && video != null)
        {
            switch (b)
            {
                case SystemMediaTransportControlsButton.Play:
                case SystemMediaTransportControlsButton.Pause: video.TogglePause(); break;
                case SystemMediaTransportControlsButton.Next: video.PlayNext(true); break;
                case SystemMediaTransportControlsButton.Previous: video.PlayPrevious(); break;
                case SystemMediaTransportControlsButton.Stop: video.Close(); break;
            }
            return;
        }
        switch (b)
        {
            case SystemMediaTransportControlsButton.Play: MusicPlayer.SetPaused(false); break;
            case SystemMediaTransportControlsButton.Pause: MusicPlayer.SetPaused(true); break;
            case SystemMediaTransportControlsButton.Next: MusicPlayer.Next(); break;
            case SystemMediaTransportControlsButton.Previous: MusicPlayer.Previous(); break;
            case SystemMediaTransportControlsButton.Stop: MusicPlayer.Stop(); break;
        }
    }

    /// <summary>Shows a song or video in the Windows media flyout.</summary>
    public static void Show(string owner, BaseItem item, bool playing)
    {
        if (_smtc == null) return;
        _owner = owner;
        try
        {
            var u = _smtc.DisplayUpdater;
            u.ClearAll();
            u.AppMediaId = Branding.AppName;
            if (owner == "music")
            {
                u.Type = MediaPlaybackType.Music;
                u.MusicProperties.Title = item.Name;
                u.MusicProperties.Artist = string.Join(", ", item.Artists ?? new());
                u.MusicProperties.AlbumArtist = item.AlbumArtist ?? "";
                u.MusicProperties.AlbumTitle = item.Album ?? "";
                if (item.IndexNumber is int n) u.MusicProperties.TrackNumber = (uint)n;
            }
            else
            {
                u.Type = MediaPlaybackType.Video;
                u.VideoProperties.Title = item.IsEpisode ? item.SeriesName ?? item.Name : item.Name;
                u.VideoProperties.Subtitle = item.IsEpisode ? $"{item.EpisodeLabel} · {item.Name}" : item.ProductionYear?.ToString() ?? "";
            }
            u.Update();
            _smtc.IsEnabled = true;
            _smtc.PlaybackStatus = playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            _ = SetThumbnailAsync(item);
        }
        catch (Exception ex) { Log.Warn("media controls: " + ex.Message); }
    }

    private static async Task SetThumbnailAsync(BaseItem item)
    {
        try
        {
            var copy = Items.Decorate(new BaseItem
            {
                Id = item.Id, Type = item.Type, ImageTags = item.ImageTags, AlbumId = item.AlbumId, AlbumPrimaryImageTag = item.AlbumPrimaryImageTag,
                SeriesId = item.SeriesId, SeriesPrimaryImageTag = item.SeriesPrimaryImageTag,
            });
            var url = copy.PosterUrl;
            if (string.IsNullOrEmpty(url) || _smtc == null) return;
            RandomAccessStreamReference thumb = url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? RandomAccessStreamReference.CreateFromUri(new Uri(url))
                : RandomAccessStreamReference.CreateFromFile(await StorageFile.GetFileFromPathAsync(Path.GetFullPath(url)));
            _smtc.DisplayUpdater.Thumbnail = thumb;
            _smtc.DisplayUpdater.Update();
        }
        catch (Exception ex) { Log.Warn("media thumbnail: " + ex.Message); }
    }

    public static void SetPlaying(bool playing, string? owner = null)
    {
        if (_smtc == null || (owner != null && owner != _owner)) return;
        try { _smtc.PlaybackStatus = playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused; }
        catch { }
    }

    public static void SetTimeline(double pos, double dur)
    {
        if (_smtc == null || dur <= 0) return;
        try
        {
            _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero, MinSeekTime = TimeSpan.Zero,
                EndTime = TimeSpan.FromSeconds(dur), MaxSeekTime = TimeSpan.FromSeconds(dur),
                Position = TimeSpan.FromSeconds(Math.Clamp(pos, 0, dur)),
            });
        }
        catch { }
    }

    public static void Clear(string owner)
    {
        if (_smtc == null || owner != _owner) return;
        try
        {
            _smtc.DisplayUpdater.ClearAll();
            _smtc.DisplayUpdater.Update();
            _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;
            _smtc.IsEnabled = false;
        }
        catch { }
        _owner = "";
    }
}
