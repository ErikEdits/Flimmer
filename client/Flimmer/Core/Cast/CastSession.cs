using System.IO;
using System.Windows;
using Flimmer.Player;

namespace Flimmer.Core.Cast;

/// <summary>
/// "Play on a device": the chosen TV / Chromecast plays instead of this PC.
/// Flimmer stays the remote: pause, seek, next episode; progress goes to the server as usual.
/// </summary>
public static class CastSession
{
    public static CastDevice? Device { get; private set; }
    public static List<CastDevice> LastFound { get; private set; } = new();
    public static BaseItem? Current => _index >= 0 && _index < _queue.Count ? _queue[_index] : null;
    public static CastStatus Status { get; private set; } = new(CastState.Idle, 0, 0, null);
    public static bool IsPlaying => Device != null && Current != null;
    public static string? LastError { get; private set; }

    /// <summary>Raised on the UI thread when device, item or state changed.</summary>
    public static event Action? Changed;

    private static ICastPlayer? _player;
    private static List<BaseItem> _queue = new();
    private static int _index = -1;
    private static string? _mediaSourceId, _playSessionId, _method;
    private static bool _isLocal, _loading, _wasPlaying;
    private static DateTime _lastReport;
    private static CancellationTokenSource? _poll;
    private static double _watchedSec;
    private static DateTime _startedUtc;

    private static void Raise() => Application.Current?.Dispatcher.BeginInvoke(() => Changed?.Invoke());

    public static async Task<List<CastDevice>> SearchAsync()
    {
        var found = await CastDiscovery.FindAsync(TimeSpan.FromSeconds(3));
        LastFound = found;
        return found;
    }

    /// <summary>Picks the device (null = this PC). Something already playing moves to the new device.</summary>
    public static async Task SelectAsync(CastDevice? device)
    {
        if (Device?.Id == device?.Id) return;
        var item = Current;
        var pos = Status.Position;
        var queue = _queue.ToList();
        var index = _index;
        await StopAsync();
        Device = device;
        _player?.Dispose();
        _player = device == null ? null : device.Kind == CastKind.Chromecast ? new ChromecastPlayer(device) : new DlnaPlayer(device);
        Log.Info(device == null ? "cast: back to this PC" : $"cast: device {device.Name} ({device.Kind})");
        Raise();
        // what was playing on the old device continues on the new one
        if (device != null && item != null) await PlayAsync(queue, index, (long)(pos * TimeSpan.TicksPerSecond));
    }

    public static async Task PlayAsync(List<BaseItem> queue, int index, long startTicks)
    {
        if (_player == null || Device == null) return;
        if (Current != null) await ReportStopAsync();
        _queue = queue;
        _index = index;
        await LoadCurrentAsync(startTicks / (double)TimeSpan.TicksPerSecond);
    }

    private static async Task LoadCurrentAsync(double startSec)
    {
        var item = Current;
        if (item == null || _player == null || Device == null) return;
        _loading = true;
        _wasPlaying = false;
        LastError = null;
        Status = new CastStatus(CastState.Loading, startSec, (item.RunTimeTicks ?? 0) / (double)TimeSpan.TicksPerSecond, Status.Volume);
        Raise();
        try
        {
            var (url, type) = await StreamFor(item, Device);
            Log.Info($"cast: {item.Name} → {Device.Name} ({_method}, {type})");
            var api = AppState.Api;
            string? image = null;
            if (api != null && AppState.IsOnline)
            {
                var imgId = item.IsEpisode && item.SeriesId != null ? item.SeriesId : item.Id;
                image = CastRelay.ServerUrl(Device.Host, $"/Items/{imgId}/Images/Primary?maxWidth=600&quality=90");
            }
            var title = item.IsEpisode ? item.SeriesName ?? item.Name : item.Name;
            var sub = item.IsEpisode ? $"{item.EpisodeLabel} · {item.Name}" : item.ProductionYear?.ToString();
            await _player.LoadAsync(url, type, title, sub, image, startSec, item.Type != "Audio");
            _startedUtc = DateTime.UtcNow;
            _watchedSec = 0;
            _lastReport = DateTime.UtcNow;
            await ReportAsync("/Sessions/Playing", startSec, false);
            StartPolling();
        }
        catch (Exception ex)
        {
            Log.Warn("cast load: " + ex.Message);
            LastError = ex.Message;
            Status = Status with { State = CastState.Idle };
        }
        finally { _loading = false; Raise(); }
    }

    /// <summary>The URL the device fetches (always through the relay in Flimmer) and its type.</summary>
    private static async Task<(string url, string type)> StreamFor(BaseItem item, CastDevice d)
    {
        var local = OfflineStore.Playable(item.Id);
        _isLocal = local != null;
        if (local != null)
        {
            _mediaSourceId = local.MediaSourceId;
            _playSessionId = null;
            _method = "DirectPlay";
            return (CastRelay.FileUrl(d.Host, local.FilePath), CastRelay.ContentType(local.FilePath));
        }
        var api = AppState.Api ?? throw new InvalidOperationException(Loc.T("Player.NotOffline"));
        if (!AppState.IsOnline) throw new InvalidOperationException(Loc.T("Player.NotOffline"));
        var info = await api.GetPlaybackInfoAsync(item.Id, AppState.Prefs.MaxStreamingBitrate, true);
        var src = info.MediaSources.First();
        _mediaSourceId = src.Id;
        _playSessionId = info.PlaySessionId;
        var container = (src.Container ?? "").Split(',')[0].ToLowerInvariant();
        string Codec(string type) => (src.MediaStreams.FirstOrDefault(s => s.Type == type)?.Codec ?? "").ToLowerInvariant();
        var audioOnly = item.Type == "Audio";
        var baseQ = $"MediaSourceId={src.Id}&DeviceId={Uri.EscapeDataString(api.DeviceId)}&api_key={api.Token}" +
                    (info.PlaySessionId != null ? $"&PlaySessionId={info.PlaySessionId}" : "");
        if (audioOnly)
        {
            _method = "DirectStream";
            return (CastRelay.ServerUrl(d.Host, $"/Audio/{item.Id}/stream?static=true&{baseQ}"), CastRelay.ContentType(container));
        }
        var direct = d.Kind == CastKind.Dlna
            || (container is "mp4" or "m4v" or "mov" or "webm" && Codec("Video") is "h264" or "vp8" or "vp9" && Codec("Audio") is "aac" or "mp3" or "opus" or "vorbis" or "flac" or "");
        if (direct && !AppState.Prefs.CastAlwaysConvert)
        {
            _method = "DirectStream";
            return (CastRelay.ServerUrl(d.Host, $"/Videos/{item.Id}/stream?static=true&{baseQ}"), CastRelay.ContentType(container));
        }
        _method = "Transcode";
        var bitrate = Math.Min(AppState.Prefs.MaxStreamingBitrate, 20_000_000);
        if (d.Kind == CastKind.Chromecast)
        {
            // HLS (h264 + aac): plays on every Chromecast
            return (CastRelay.ServerUrl(d.Host, $"/Videos/{item.Id}/master.m3u8?{baseQ}&VideoCodec=h264&AudioCodec=aac&MaxAudioChannels=2" +
                $"&VideoBitrate={bitrate}&AudioBitrate=192000&SegmentContainer=ts&MinSegments=1&BreakOnNonKeyFrames=True"), "application/x-mpegURL");
        }
        return (CastRelay.ServerUrl(d.Host, $"/Videos/{item.Id}/stream.ts?{baseQ}&VideoCodec=h264&AudioCodec=aac&MaxAudioChannels=2&VideoBitrate={bitrate}&AudioBitrate=192000"), "video/mp2t");
    }

    private static void StartPolling()
    {
        _poll?.Cancel();
        var cts = new CancellationTokenSource();
        _poll = cts;
        _ = Task.Run(async () =>
        {
            var lastTick = DateTime.UtcNow;
            var idleCount = 0;
            while (!cts.IsCancellationRequested)
            {
                try { await Task.Delay(1000, cts.Token); } catch { return; }
                if (_player == null || _loading) continue;
                CastStatus st;
                try { st = await _player.GetStatusAsync(); }
                catch (Exception ex) { Log.Warn("cast status: " + ex.Message); continue; }
                var now = DateTime.UtcNow;
                if (st.State == CastState.Playing) { _watchedSec += (now - lastTick).TotalSeconds; _wasPlaying = true; }
                lastTick = now;
                if (st.Duration <= 0) st = st with { Duration = Status.Duration };
                if (st.Volume == null) st = st with { Volume = Status.Volume };
                var before = Status;
                idleCount = st.State == CastState.Idle && _wasPlaying ? idleCount + 1 : 0;
                // a stopped device keeps the last known position (DLNA reports 0 after "stopped")
                if (st.State == CastState.Idle && _wasPlaying) st = st with { Position = before.Position };
                Status = st;
                Raise();
                if (st.State is CastState.Playing or CastState.Paused && (now - _lastReport).TotalSeconds >= 10)
                {
                    _lastReport = now;
                    await ReportAsync("/Sessions/Playing/Progress", st.Position, st.State == CastState.Paused);
                }
                var nearEnd = before.Duration > 0 && before.Position >= before.Duration - 5;
                if (st.State == CastState.Ended || (idleCount >= 2 && nearEnd))
                {
                    // end of the episode: the next one
                    await Application.Current.Dispatcher.InvokeAsync(async () => await OnEndedAsync());
                    return;
                }
                if (idleCount >= 3)
                {
                    // stopped on the device itself (remote of the TV)
                    Log.Info("cast: stopped on the device");
                    await Application.Current.Dispatcher.InvokeAsync(async () => await StopAsync(sendStop: false));
                    return;
                }
            }
        });
    }

    private static async Task OnEndedAsync()
    {
        Status = Status with { Position = Status.Duration, State = CastState.Ended };
        await ReportStopAsync(played: true);
        if (_index < _queue.Count - 1)
        {
            _index++;
            await LoadCurrentAsync(0);
        }
        else
        {
            _queue = new();
            _index = -1;
            Raise();
        }
    }

    public static async Task TogglePauseAsync()
    {
        if (_player == null) return;
        try
        {
            if (Status.State == CastState.Playing) { await _player.PauseAsync(); Status = Status with { State = CastState.Paused }; }
            else { await _player.PlayAsync(); Status = Status with { State = CastState.Playing }; }
            Raise();
            await ReportAsync("/Sessions/Playing/Progress", Status.Position, Status.State == CastState.Paused);
        }
        catch (Exception ex) { Fail(ex); }
    }

    public static async Task SeekAsync(double seconds)
    {
        if (_player == null) return;
        try
        {
            seconds = Math.Clamp(seconds, 0, Math.Max(0, Status.Duration - 1));
            await _player.SeekAsync(seconds);
            Status = Status with { Position = seconds };
            Raise();
        }
        catch (Exception ex) { Fail(ex); }
    }

    public static async Task SetVolumeAsync(int percent)
    {
        if (_player == null) return;
        try { await _player.SetVolumeAsync(percent); Status = Status with { Volume = percent }; Raise(); }
        catch (Exception ex) { Fail(ex); }
    }

    public static async Task NextAsync(int step = 1)
    {
        if (_index + step < 0 || _index + step >= _queue.Count) return;
        await ReportStopAsync();
        _index += step;
        await LoadCurrentAsync(0);
    }

    public static bool HasNext => _index < _queue.Count - 1;
    public static bool HasPrev => _index > 0;

    public static async Task StopAsync(bool sendStop = true)
    {
        _poll?.Cancel();
        if (Current == null) return;
        try { if (_player != null && sendStop) await _player.StopAsync(); } catch (Exception ex) { Log.Warn("cast stop: " + ex.Message); }
        await ReportStopAsync();
        _queue = new();
        _index = -1;
        Status = new CastStatus(CastState.Idle, 0, 0, Status.Volume);
        Raise();
    }

    private static void Fail(Exception ex)
    {
        Log.Warn("cast: " + ex.Message);
        LastError = ex.Message;
        Raise();
    }

    private static async Task ReportAsync(string path, double pos, bool paused)
    {
        var item = Current;
        if (item == null) return;
        var ticks = (long)(pos * TimeSpan.TicksPerSecond);
        if (_isLocal) OfflineStore.RecordProgress(item.Id, ticks, false, dirty: !AppState.IsOnline);
        if (!AppState.IsOnline || AppState.Api == null) return;
        try
        {
            var body = new
            {
                ItemId = item.Id, MediaSourceId = _mediaSourceId, PlaySessionId = _playSessionId, PositionTicks = ticks,
                IsPaused = paused, CanSeek = true, PlayMethod = _method ?? "DirectStream",
            };
            if (path.EndsWith("/Progress")) await AppState.Api.ReportProgressAsync(body);
            else await AppState.Api.ReportStartAsync(body);
        }
        catch (Exception ex) { Log.Warn("cast report: " + ex.Message); }
    }

    private static async Task ReportStopAsync(bool played = false)
    {
        var item = Current;
        if (item == null || (!_wasPlaying && Status.Position <= 0)) return;
        var runtime = item.RunTimeTicks ?? (long)(Status.Duration * TimeSpan.TicksPerSecond);
        var posTicks = (long)(Status.Position * TimeSpan.TicksPerSecond);
        played = played || (runtime > 0 && posTicks >= runtime * 0.9);
        var sent = false;
        if (AppState.IsOnline && AppState.Api != null)
        {
            try
            {
                await AppState.Api.ReportStoppedAsync(new { ItemId = item.Id, MediaSourceId = _mediaSourceId, PlaySessionId = _playSessionId, PositionTicks = played ? runtime : posTicks });
                if (played) await AppState.Api.MarkPlayedAsync(item.Id);
                sent = true;
            }
            catch (Exception ex) { Log.Warn("cast report stop: " + ex.Message); }
        }
        if (!sent || OfflineStore.Get(item.Id) != null)
            OfflineStore.RecordProgress(item.Id, played ? 0 : posTicks, played, dirty: !sent);
        if (!sent && _watchedSec > 5)
            OfflineStore.AddSession(new OfflineSession
            {
                ItemId = item.Id, StartedUtc = _startedUtc, EndedUtc = DateTime.UtcNow,
                WatchedTicks = (long)(_watchedSec * TimeSpan.TicksPerSecond), PositionTicks = posTicks, Played = played,
            });
        if (!sent) OfflineStore.Save();
        item.UserData ??= new UserItemData();
        item.UserData.PlaybackPositionTicks = played ? 0 : posTicks;
        item.UserData.Played = played || item.UserData.Played;
        _wasPlaying = false;
    }
}
