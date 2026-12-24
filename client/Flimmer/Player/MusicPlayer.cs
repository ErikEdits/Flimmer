using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Flimmer.Core;

namespace Flimmer.Player;

public enum RepeatMode { Off, All, One }

/// <summary>
/// Music playback with its own audio-only mpv. The mpv playlist always mirrors <see cref="Queue"/>,
/// so mpv can play gapless and load the next song early.
/// </summary>
public static class MusicPlayer
{
    public static readonly int[] EqFreqs = { 31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };

    private static Mpv? _mpv;
    private static readonly List<BaseItem> _queue = new();
    private static List<BaseItem>? _unshuffled;
    private static DispatcherTimer? _timer;
    private static bool _ended;          // queue played to the end (mpv idle)
    private static bool _endedNaturally; // last end-file was "eof"
    private static bool _radioLoading;

    // reporting state of the song that is playing
    private static string? _reportedId;
    private static double _resumeAt; // podcast: seek here once the file is loaded
    private static DateTime _startedUtc;
    private static double _listened, _lastPos;

    public static IReadOnlyList<BaseItem> Queue => _queue;
    public static int Index { get; private set; } = -1;
    public static BaseItem? Current => Index >= 0 && Index < _queue.Count ? _queue[Index] : null;
    public static bool IsActive => Current != null;
    public static bool Paused { get; private set; }
    public static bool IsPlaying => IsActive && !Paused && !_ended;
    public static double Position { get; private set; }
    public static double Duration { get; private set; }
    public static bool Shuffle { get; private set; }
    public static RepeatMode Repeat { get; private set; }
    public static bool Radio { get; private set; }
    public static List<LyricLine> Lyrics { get; private set; } = new();

    /// <summary>Songs were added, removed or moved.</summary>
    public static event Action? QueueChanged;
    /// <summary>Another song, pause, shuffle, repeat or radio changed.</summary>
    public static event Action? StateChanged;
    public static event Action? PositionChanged;
    public static event Action? LyricsChanged;

    private static Dispatcher UI => Application.Current.Dispatcher;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ------------------------------------------------------------ mpv

    private static Mpv Ensure()
    {
        if (_mpv != null) return _mpv;
        var p = AppState.Prefs;
        var m = new Mpv();
        m.SetOption("vo", "null");
        m.SetOption("video", "no");
        m.SetOption("audio-display", "no");
        m.SetOption("idle", "yes");
        m.SetOption("keep-open", "no");
        m.SetOption("gapless-audio", p.MusicGapless ? "yes" : "no");
        m.SetOption("prefetch-playlist", "yes");
        m.SetOption("input-default-bindings", "no");
        m.SetOption("volume-max", "150");
        m.SetOption("volume", Math.Clamp(p.MusicVolume, 0, 150).ToString(Inv));
        m.SetOption("cache", "yes");
        m.SetOption("demuxer-max-bytes", "64MiB");
        m.SetOption("audio-client-name", "Flimmer");
        m.SetOption("replaygain", "album");
        m.Initialize();
        m.ObserveDouble("time-pos");
        m.ObserveDouble("duration");
        m.ObserveFlag("pause");
        m.ObserveLong("playlist-pos");
        m.ObserveFlag("idle-active");
        m.PropertyChanged += (n, v) => UI.BeginInvoke(() => OnProp(n, v));
        m.Event += (id, reason) =>
        {
            if (id == Mpv.EventId.EndFile) UI.BeginInvoke(() => _endedNaturally = reason == 0);
        };
        _mpv = m;
        ApplyEqualizer();
        ApplyRepeat();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Log.Info("Music player ready");
        return m;
    }

    private static void OnProp(string name, object? v)
    {
        switch (name)
        {
            case "time-pos":
                var pos = v as double? ?? 0;
                if (!Paused && pos > _lastPos && pos - _lastPos < 2) _listened += pos - _lastPos;
                _lastPos = pos;
                Position = pos;
                PositionChanged?.Invoke();
                break;
            case "duration":
                Duration = v as double? ?? Duration;
                if (_resumeAt > 0 && v is double d && d > _resumeAt + 5)
                {
                    var r = _resumeAt;
                    _resumeAt = 0;
                    Seek(r);
                }
                break;
            case "pause":
                Paused = v as bool? ?? false;
                AfterPauseChanged();
                break;
            case "playlist-pos":
                OnPlaylistPos((int)(v as long? ?? -1));
                break;
            case "idle-active":
                if (v is true && IsActive && _reportedId != null)
                {
                    // the queue ran out
                    FinishReport(_endedNaturally);
                    _ended = true;
                    Position = 0;
                    MediaControls.SetPlaying(false);
                    _ = DiscordRpc.ClearAsync();
                    Power.KeepAwake(false);
                    StateChanged?.Invoke();
                }
                break;
        }
    }

    private static void OnPlaylistPos(int p)
    {
        if (p < 0 || p >= _queue.Count) return;
        if (p == Index && _reportedId == _queue[p].Id) return; // our own index fix after remove/move
        FinishReport(_endedNaturally);
        _endedNaturally = false;
        _ended = false;
        Index = p;
        var item = _queue[p];
        Position = 0;
        _lastPos = 0;
        Duration = item.RunTimeTicks is long t ? t / (double)TimeSpan.TicksPerSecond : 0;
        StartReport(item);
        _ = LoadLyricsAsync(item);
        MediaControls.Show("music", item, !Paused);
        _ = DiscordRpc.SetListeningAsync(item, 0, Duration, Paused);
        Log.Info($"Music: {item.Name} ({Index + 1}/{_queue.Count})");
        if (Radio && Index >= _queue.Count - 2) _ = ExtendRadioAsync();
        StateChanged?.Invoke();
    }

    private static void AfterPauseChanged()
    {
        if (!IsActive) return;
        MediaControls.SetPlaying(!Paused && !_ended);
        Power.KeepAwake(false);
        if (Current is { } c) _ = DiscordRpc.SetListeningAsync(c, Position, Duration, Paused);
        if (_reportedId != null) _ = ReportProgressAsync(Paused ? "pause" : "unpause");
        StateChanged?.Invoke();
    }

    private static void Tick()
    {
        if (!IsPlaying) return;
        MediaControls.SetTimeline(Position, Duration);
        _ = ReportProgressAsync("timeupdate");
    }

    private static string? UrlFor(BaseItem i)
    {
        if (Podcasts.IsPodcast(i)) return Podcasts.UrlFor(i);
        var local = OfflineStore.Playable(i.Id);
        if (local != null) return local.FilePath;
        if (AppState.IsOnline && AppState.Api != null) return AppState.Api.AudioStreamUrl(i.Id);
        return null;
    }

    // ------------------------------------------------------------ playing

    /// <summary>Replaces the queue and starts playing at <paramref name="start"/>.</summary>
    public static Task PlayAsync(IList<BaseItem> items, int start = 0, bool shuffle = false, bool radio = false)
    {
        if (!Mpv.IsAvailable()) { Dialogs.Error(Loc.T("Player.NoMpv")); return Task.CompletedTask; }
        var startId = items.Count > 0 ? items[Math.Clamp(start, 0, items.Count - 1)].Id : null;
        var list = items.Where(i => UrlFor(i) != null).GroupBy(i => i.Id).Select(g => g.First()).ToList();
        if (list.Count == 0) { Dialogs.Error(Loc.T("Player.NotOffline")); return Task.CompletedTask; }
        PlayerLauncher.Current?.Close(); // one thing at a time: music stops the video
        var m = Ensure();
        FinishReport(false);

        var startIdx = Math.Max(0, list.FindIndex(i => i.Id == startId));
        _unshuffled = null;
        Shuffle = shuffle;
        if (shuffle)
        {
            _unshuffled = list.ToList();
            var first = shuffle && start == 0 && items.Count > 1 && startId == items[0].Id ? list[Random.Shared.Next(list.Count)] : list[startIdx];
            list = new[] { first }.Concat(list.Where(i => i != first).OrderBy(_ => Random.Shared.Next())).ToList();
            startIdx = 0;
        }
        Radio = radio || AppState.Prefs.MusicAutoRadio;

        _queue.Clear();
        _queue.AddRange(list);
        Index = -1;
        _reportedId = null;
        _ended = false;
        m.Command("stop");
        foreach (var i in list) m.Command("loadfile", UrlFor(i)!, "append");
        m.Set("pause", false);
        m.Command("playlist-play-index", startIdx.ToString(Inv));
        QueueChanged?.Invoke();
        StateChanged?.Invoke();
        return Task.CompletedTask;
    }

    /// <summary>Plays all songs of an album (or starts at one of them).</summary>
    public static async Task PlayAlbumAsync(BaseItem album, int start = 0, bool shuffle = false)
    {
        var tracks = await TracksOfAsync(album);
        await PlayAsync(tracks, start, shuffle);
    }

    /// <summary>Starts "radio": the song (or album/artist) plus similar songs from the server, refilled as it plays.</summary>
    public static async Task PlayRadioAsync(BaseItem seed)
    {
        var api = AppState.Api;
        if (!AppState.IsOnline || api == null) { Dialogs.Error(Loc.T("Music.RadioOffline")); return; }
        try
        {
            var mix = await api.GetInstantMixAsync(seed.Id, 40);
            if (seed.Type == "Audio") mix = new[] { seed }.Concat(mix.Where(x => x.Id != seed.Id)).ToList();
            await PlayAsync(mix, 0, radio: true);
        }
        catch (Exception ex) { Log.Warn("radio: " + ex.Message); Dialogs.Error(ex.Message); }
    }

    public static async Task<List<BaseItem>> TracksOfAsync(BaseItem container)
    {
        if (container.Type == "Audio") return new() { container };
        if (AppState.IsOnline && AppState.Api != null)
        {
            return container.Type == "MusicArtist"
                ? await AppState.Api.GetArtistTracksAsync(container.Id)
                : await AppState.Api.GetAlbumTracksAsync(container.Id);
        }
        return OfflineStore.AllDownloads().Where(d => d.FileAvailable && d.Item.Type == "Audio"
                && (d.Item.AlbumId == container.Id || (container.Type == "MusicArtist" && (d.Item.AlbumArtist == container.Name || d.Item.Artists?.Contains(container.Name) == true))))
            .Select(d => d.Item).OrderBy(i => i.Album).ThenBy(i => i.ParentIndexNumber ?? 1).ThenBy(i => i.IndexNumber ?? 0).ToList();
    }

    private static async Task ExtendRadioAsync()
    {
        if (_radioLoading || Current is not { } seed || !AppState.IsOnline || AppState.Api == null) return;
        _radioLoading = true;
        try
        {
            var have = _queue.Select(q => q.Id).ToHashSet();
            var more = (await AppState.Api.GetInstantMixAsync(seed.Id, 40)).Where(x => !have.Contains(x.Id)).Take(15).ToList();
            if (more.Count > 0) AddToQueue(more);
            Log.Info($"Radio: {more.Count} more songs");
        }
        catch (Exception ex) { Log.Warn("radio: " + ex.Message); }
        finally { _radioLoading = false; }
    }

    public static void TogglePause()
    {
        if (_mpv == null || !IsActive) return;
        if (_ended) { Jump(Index); return; }
        _mpv.Set("pause", !Paused);
    }

    public static void SetPaused(bool paused)
    {
        if (_mpv == null || !IsActive || _ended || Paused == paused) return;
        _mpv.Set("pause", paused);
    }

    /// <summary>Called when a video starts.</summary>
    public static void Pause() => SetPaused(true);

    /// <summary>Remote control from another Jellyfin app.</summary>
    public static void Remote(string command, long? seekTicks)
    {
        switch (command)
        {
            case "Stop": Stop(); break;
            case "Pause": SetPaused(true); break;
            case "Unpause": SetPaused(false); break;
            case "PlayPause": SetPaused(!Paused); break;
            case "NextTrack": Next(); break;
            case "PreviousTrack": Previous(); break;
            case "Seek" when seekTicks is long t: Seek(t / (double)TimeSpan.TicksPerSecond); break;
        }
    }

    public static void Next()
    {
        if (_mpv == null || !IsActive) return;
        if (Index < _queue.Count - 1) _mpv.Command("playlist-next", "force");
        else if (Repeat == RepeatMode.All) Jump(0);
    }

    public static void Previous()
    {
        if (_mpv == null || !IsActive) return;
        if (Position > 3 || Index == 0) Seek(0);
        else Jump(Index - 1);
    }

    public static void Jump(int index)
    {
        if (_mpv == null || index < 0 || index >= _queue.Count) return;
        if (index == Index) _reportedId = null; // replaying the same song counts again
        _ended = false;
        _mpv.Set("pause", false);
        _mpv.Command("playlist-play-index", index.ToString(Inv));
    }

    public static void Seek(double sec)
    {
        if (_mpv == null || !IsActive || _ended) return;
        _mpv.CommandAsync("seek", Math.Max(0, sec).ToString(Inv), "absolute");
        Position = sec;
        _lastPos = sec;
        MediaControls.SetTimeline(sec, Duration);
    }

    public static double Volume => AppState.Prefs.MusicVolume;

    public static void SetVolume(double v, bool save = false)
    {
        AppState.Prefs.MusicVolume = (int)Math.Clamp(v, 0, 150);
        _mpv?.Set("volume", AppState.Prefs.MusicVolume);
        if (save) AppState.SavePrefs();
    }

    // ------------------------------------------------------------ queue

    public static void PlayNext(IEnumerable<BaseItem> items) => Insert(items, IsActive ? Index + 1 : 0);

    public static void AddToQueue(IEnumerable<BaseItem> items) => Insert(items, _queue.Count);

    private static void Insert(IEnumerable<BaseItem> items, int at)
    {
        var list = items.Where(i => UrlFor(i) != null).ToList();
        if (list.Count == 0) return;
        if (!IsActive || _mpv == null) { _ = PlayAsync(list); return; }
        foreach (var i in list)
        {
            _mpv.Command("loadfile", UrlFor(i)!, "append");
            var last = _queue.Count;
            if (at < last) _mpv.Command("playlist-move", last.ToString(Inv), at.ToString(Inv));
            _queue.Insert(at, i);
            _unshuffled?.Add(i);
            at++;
        }
        QueueChanged?.Invoke();
    }

    public static void Remove(int index)
    {
        if (_mpv == null || index < 0 || index >= _queue.Count || index == Index) return;
        _mpv.Command("playlist-remove", index.ToString(Inv));
        var it = _queue[index];
        _queue.RemoveAt(index);
        _unshuffled?.Remove(it);
        if (index < Index) Index--;
        QueueChanged?.Invoke();
    }

    public static void Move(int from, int to)
    {
        if (_mpv == null || from == to || from < 0 || to < 0 || from >= _queue.Count || to >= _queue.Count) return;
        _mpv.Command("playlist-move", from.ToString(Inv), (to > from ? to + 1 : to).ToString(Inv));
        var it = _queue[from];
        _queue.RemoveAt(from);
        _queue.Insert(to, it);
        if (from == Index) Index = to;
        else if (from < Index && to >= Index) Index--;
        else if (from > Index && to <= Index) Index++;
        QueueChanged?.Invoke();
    }

    /// <summary>Removes the songs after the current one.</summary>
    public static void ClearUpcoming()
    {
        if (_mpv == null) return;
        for (var k = _queue.Count - 1; k > Index; k--)
        {
            _mpv.Command("playlist-remove", k.ToString(Inv));
            _queue.RemoveAt(k);
        }
        QueueChanged?.Invoke();
    }

    /// <summary>Stops music and empties the queue.</summary>
    public static void Stop()
    {
        FinishReport(false);
        _mpv?.Command("stop");
        _queue.Clear();
        _unshuffled = null;
        Index = -1;
        Position = Duration = 0;
        Lyrics = new();
        Radio = false;
        MediaControls.Clear("music");
        _ = DiscordRpc.ClearAsync();
        QueueChanged?.Invoke();
        StateChanged?.Invoke();
    }

    public static void ToggleShuffle()
    {
        if (_mpv == null || !IsActive) return;
        if (!Shuffle)
        {
            _unshuffled = _queue.ToList();
            ReplaceUpcoming(_queue.Skip(Index + 1).OrderBy(_ => Random.Shared.Next()).ToList());
            Shuffle = true;
        }
        else
        {
            var upcoming = _queue.Skip(Index + 1).ToList();
            var ids = upcoming.Select(u => u.Id).ToHashSet();
            var order = (_unshuffled ?? upcoming).Where(x => ids.Contains(x.Id)).ToList();
            order.AddRange(upcoming.Where(u => !order.Contains(u)));
            ReplaceUpcoming(order);
            Shuffle = false;
            _unshuffled = null;
        }
        StateChanged?.Invoke();
    }

    private static void ReplaceUpcoming(List<BaseItem> upcoming)
    {
        for (var k = _queue.Count - 1; k > Index; k--) _mpv!.Command("playlist-remove", k.ToString(Inv));
        _queue.RemoveRange(Index + 1, _queue.Count - Index - 1);
        foreach (var i in upcoming)
        {
            if (UrlFor(i) is not { } url) continue;
            _mpv!.Command("loadfile", url, "append");
            _queue.Add(i);
        }
        QueueChanged?.Invoke();
    }

    public static void CycleRepeat()
    {
        Repeat = Repeat switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off };
        ApplyRepeat();
        StateChanged?.Invoke();
    }

    private static void ApplyRepeat()
    {
        if (_mpv == null) return;
        _mpv.Set("loop-playlist", Repeat == RepeatMode.All ? "inf" : "no");
        _mpv.Set("loop-file", Repeat == RepeatMode.One ? "inf" : "no");
    }

    public static void ToggleRadio()
    {
        Radio = !Radio;
        if (Radio && IsActive && Index >= _queue.Count - 2) _ = ExtendRadioAsync();
        StateChanged?.Invoke();
    }

    // ------------------------------------------------------------ equalizer

    public static void ApplyEqualizer()
    {
        if (_mpv == null) return;
        var p = AppState.Prefs;
        if (p.EqBands.Length != EqFreqs.Length) p.EqBands = new double[EqFreqs.Length];
        if (!p.EqEnabled || p.EqBands.All(b => Math.Abs(b) < 0.05))
        {
            _mpv.Command("af", "clr", "");
            return;
        }
        // Lower the overall level by the strongest boost so loud songs do not clip.
        var pre = -Math.Max(0, p.EqBands.Max());
        var bands = string.Join(",", p.EqBands.Select((g, i) => $"equalizer=f={EqFreqs[i]}:t=o:w=1:g={g.ToString("0.#", Inv)}"));
        _mpv.Command("af", "set", $"lavfi=[volume={pre.ToString("0.#", Inv)}dB,{bands}]");
    }

    public static readonly (string key, double[] bands)[] EqPresets =
    {
        ("Music.EqFlat", new double[10]),
        ("Music.EqBass", new double[] { 6, 5, 4, 2, 0, 0, 0, 0, 0, 0 }),
        ("Music.EqTreble", new double[] { 0, 0, 0, 0, 0, 1, 2, 4, 5, 6 }),
        ("Music.EqVocal", new double[] { -2, -2, -1, 1, 3, 4, 3, 1, 0, -1 }),
        ("Music.EqRock", new double[] { 4, 3, 2, 0, -1, -1, 1, 2, 3, 4 }),
    };

    // ------------------------------------------------------------ lyrics

    private static async Task LoadLyricsAsync(BaseItem item)
    {
        Lyrics = new();
        LyricsChanged?.Invoke();
        var result = new List<LyricLine>();
        try
        {
            var dl = OfflineStore.Get(item.Id);
            var file = dl != null ? Path.ChangeExtension(dl.FilePath, ".lyrics.json") : null;
            if (file != null && File.Exists(file))
                result = JsonSerializer.Deserialize<LyricsDto>(await File.ReadAllTextAsync(file))?.Lyrics ?? new();
            else if (item.HasLyrics != false && AppState.IsOnline && AppState.Api != null)
                result = (await AppState.Api.GetLyricsAsync(item.Id)).Lyrics;
        }
        catch (ApiException) { } // no lyrics for this song
        catch (Exception ex) { Log.Warn("lyrics: " + ex.Message); }
        if (Current?.Id != item.Id) return;
        Lyrics = result;
        LyricsChanged?.Invoke();
    }

    /// <summary>Index of the synced lyric line at the current position, or -1.</summary>
    public static int LyricIndex()
    {
        var ticks = (long)(Position * TimeSpan.TicksPerSecond);
        var idx = -1;
        for (var i = 0; i < Lyrics.Count; i++)
        {
            if (Lyrics[i].Start is long s && s <= ticks) idx = i;
            else if (Lyrics[i].Start != null) break;
        }
        return idx;
    }

    // ------------------------------------------------------------ server reports

    private static void StartReport(BaseItem item)
    {
        _reportedId = item.Id;
        _startedUtc = DateTime.UtcNow;
        _listened = 0;
        if (Podcasts.IsPodcast(item))
        {
            // podcasts are not on the Jellyfin server: continue where it was left
            _resumeAt = Podcasts.Position(item.Id) is { Played: false, Seconds: > 5 } p ? p.Seconds : 0;
            return;
        }
        if (!AppState.IsOnline || AppState.Api == null) return;
        _ = Safe(() => AppState.Api.ReportStartAsync(new
        {
            ItemId = item.Id, PositionTicks = 0L, IsPaused = false, CanSeek = true, PlayMethod = "DirectPlay",
            NowPlayingQueue = _queue.Select(q => new { Id = q.Id }).Take(100).ToList(),
        }), "report start");
    }

    private static Task ReportProgressAsync(string evt)
    {
        if (Current is { } pc && Podcasts.IsPodcast(pc) && _reportedId == pc.Id)
        {
            if (Position > 5 && _resumeAt == 0) Podcasts.SavePosition(pc.Id, Position, false, save: evt != "timeupdate");
            return Task.CompletedTask;
        }
        if (_reportedId == null || !AppState.IsOnline || AppState.Api == null) return Task.CompletedTask;
        return Safe(() => AppState.Api.ReportProgressAsync(new
        {
            ItemId = _reportedId, PositionTicks = (long)(Position * TimeSpan.TicksPerSecond), IsPaused = Paused, CanSeek = true,
            PlayMethod = "DirectPlay", EventName = evt,
        }), "report progress");
    }

    private static void FinishReport(bool natural)
    {
        if (_reportedId == null) return;
        var id = _reportedId;
        _reportedId = null;
        var item = _queue.FirstOrDefault(q => q.Id == id);
        var runtime = item?.RunTimeTicks ?? (long)(Duration * TimeSpan.TicksPerSecond);
        var pos = natural ? runtime : (long)(Position * TimeSpan.TicksPerSecond);
        var played = natural || (runtime > 0 && pos >= runtime * 0.9);
        if (item != null && Podcasts.IsPodcast(item))
        {
            // played: to the end, or (long episodes) less than 30 s left, i.e. only the outro is missing
            var nearEnd = Duration > 0 && (Position >= Duration * 0.97 || (Duration > 600 && Duration - Position < 30));
            if (played || nearEnd || Position > 5) Podcasts.SavePosition(id, Position, natural || nearEnd);
            return;
        }
        var listened = _listened;
        var started = _startedUtc;
        _ = Task.Run(async () =>
        {
            var sent = false;
            if (AppState.IsOnline && AppState.Api != null)
            {
                try
                {
                    await AppState.Api.ReportStoppedAsync(new { ItemId = id, PositionTicks = pos });
                    sent = true;
                }
                catch (Exception ex) { Log.Warn("report stop: " + ex.Message); }
            }
            if (sent) return;
            await UI.InvokeAsync(() =>
            {
                if (listened > 5)
                    OfflineStore.AddSession(new OfflineSession
                    {
                        ItemId = id, StartedUtc = started, EndedUtc = DateTime.UtcNow,
                        WatchedTicks = (long)(listened * TimeSpan.TicksPerSecond), PositionTicks = pos, Played = played,
                    });
                if (played) OfflineStore.RecordProgress(id, 0, true, dirty: true);
                OfflineStore.Save();
            });
        });
    }

    private static async Task Safe(Func<Task> run, string what)
    {
        try { await run(); }
        catch (Exception ex) { Log.Warn($"{what}: {ex.Message}"); }
    }

    /// <summary>Reads an mpv property (self test).</summary>
    public static string? MpvGet(string name) => _mpv?.Get(name);

    /// <summary>App exit.</summary>
    public static void Shutdown()
    {
        FinishReport(false);
        _timer?.Stop();
        try { _mpv?.Dispose(); } catch { }
        _mpv = null;
    }
}
