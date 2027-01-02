using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Flimmer.Core;

namespace Flimmer.Player;

/// <summary>Native child window that mpv renders into.</summary>
public sealed class MpvHost : HwndHost
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int exStyle, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);

    public IntPtr Handle { get; private set; }

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000, WS_CLIPSIBLINGS = 0x04000000;
        Handle = CreateWindowEx(0, "static", "", WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS, 0, 0, 1, 1, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return new HandleRef(this, Handle);
    }

    protected override void DestroyWindowCore(HandleRef hwnd) => DestroyWindow(hwnd.Handle);
}

/// <summary>The video player inside the main window: mpv surface + transparent control overlay, queue handling, progress reporting, offline recording.</summary>
public sealed class PlayerView : Grid
{
    private readonly List<BaseItem> _queue;
    private int _index;
    private long _startTicks;
    private readonly MpvHost _host = new();
    private ControlsOverlay _ui = null!;
    private Mpv? _mpv;
    private PlayEntry? _entry;
    private List<MediaSegment> _segments = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _clickTimer = new() { Interval = TimeSpan.FromMilliseconds(260) };
    private DispatcherTimer? _osdTimer;

    // live state (written from the mpv thread, read on the UI thread)
    private double _pos, _dur, _cacheTime, _cacheDur;
    private double _prebufferTarget;
    private DateTime _lastBufferLog = DateTime.MinValue, _discordAt = DateTime.UtcNow;
    private double _discordPos;
    private bool _paused = true, _buffering, _eof, _fileLoaded;
    private double _volume = 100;
    private bool _muted;

    private bool _prebuffering;
    private DateTime _prebufferUntil;
    private DateTime _lastReport;
    private DateTime _sessionStartUtc;
    private double _watchedSec;
    private DateTime _lastTickUtc = DateTime.UtcNow;
    private bool _stopped;
    private int _autoAdvanced;
    private bool _userActive = true;
    private int _nextCountdown = -1;
    private bool _nextCancelled;
    private bool _introSkippedAuto;
    private long? _maxBitrateOverride;
    private bool _pip;
    private Rect _restoreBounds;
    private WindowState _restoreState;
    private bool _fullscreen;
    private TrickplayInfo? _trick;
    private int _trickWidth;
    private bool _closing;
    private PlayEntry? _prefetched;      // next episode already handed to mpv (playlist entry 2)
    private bool _prefetchStarted;

    private readonly MainWindow _win;
    public event Action? Closed;

    /// <summary>Text for the main window title while playing.</summary>
    private string Title { set => _win.Title = value; }

    /// <summary>Started by SyncPlay: the group decides about pause, play and seek.</summary>
    public bool SyncControlled { get; }
    public string? ItemId => _entry?.Item.Id;
    public double PositionSeconds => _pos;
    public bool IsPaused => _paused;
    public bool IsReady => _fileLoaded && !_buffering;
    public void SyncSetPaused(bool paused) => _mpv?.Set("pause", paused);
    public void SyncSeek(double sec) => _mpv?.Command("seek", Math.Max(0, sec).ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
    private Views.ChatPanel? _chat;

    public PlayerView(List<BaseItem> queue, long startTicks, bool syncControlled = false)
    {
        SyncControlled = syncControlled;
        _queue = queue;
        _startTicks = startTicks;
        _win = (MainWindow)Application.Current.MainWindow;
        Background = Brushes.Black;
        Children.Add(_host);

        Loaded += async (_, _) =>
        {
            if (_ui != null) return; // re-parented (mini player) – already running
            _win.TaskbarItemInfo = BuildTaskbar();
            if (SyncControlled)
            {
                SyncPlay.ChatReceived += OnSyncChat;
                SyncPlay.Notice += OnSyncNotice;
            }
            _ui = new ControlsOverlay(this, _win);
            AddPluginButtons();
            Core.Plugins.PluginRegistry.Changed += OnPluginsChanged;
            SyncOverlay();
            _ui.Show();
            _ui.Activate();
            InitMpv();
            await LoadAsync(_index, _startTicks);
        };
        _win.LocationChanged += OnWindowMoved;
        _win.SizeChanged += OnWindowMoved;
        _win.StateChanged += OnWindowMoved;
        SizeChanged += (_, _) => SyncOverlay();

        _tick.Tick += (_, _) => OnTick();
        DiscordRpc.PosterReady += OnPosterReady;
        _hide.Tick += (_, _) => HideControls();
        _clickTimer.Tick += (_, _) => { _clickTimer.Stop(); TogglePause(); };
        Power.KeepAwake(true);
        Log.Info($"Player open: {queue.FirstOrDefault()?.Name} (+{queue.Count - 1} in queue)");
    }

    // ------------------------------------------------------------ setup

    private void InitMpv()
    {
        var p = AppState.Prefs;
        _mpv = new Mpv();
        var m = _mpv;
        m.SetOption("wid", _host.Handle.ToInt64().ToString(CultureInfo.InvariantCulture));
        m.SetOption("vo", "gpu-next");
        m.SetOption("hwdec", AppState.Device.HardwareDecoding ? "auto-safe" : "no");
        m.SetOption("deinterlace", "auto"); // TV recordings / live TV: no comb stripes, progressive video stays untouched
        m.SetOption("keep-open", "always");      // stop at the end, Flimmer decides what comes next
        m.SetOption("prefetch-playlist", "yes"); // next episode starts loading once this one is fully buffered
        m.SetOption("idle", "yes");
        m.SetOption("osc", "no");
        m.SetOption("osd-level", "0");
        m.SetOption("input-default-bindings", "no");
        m.SetOption("input-vo-keyboard", "no");
        m.SetOption("input-cursor", "no");
        m.SetOption("cursor-autohide", "no");
        m.SetOption("terminal", "no");
        m.SetOption("user-agent", $"Flimmer/{JellyfinApi.ClientVersion}");
        // Buffer: keep BufferAheadSeconds read ahead, wait at start (see prebuffer below)
        m.SetOption("cache", "yes");
        m.SetOption("cache-secs", p.BufferAheadSeconds.ToString(CultureInfo.InvariantCulture));
        m.SetOption("demuxer-readahead-secs", p.BufferAheadSeconds.ToString(CultureInfo.InvariantCulture));
        m.SetOption("demuxer-max-bytes", $"{Math.Max(64, p.BufferMaxMb)}MiB");
        m.SetOption("demuxer-max-back-bytes", "256MiB");
        m.SetOption("cache-pause", "yes");
        m.SetOption("cache-pause-wait", Math.Clamp(p.StartDelaySeconds, 3, 60).ToString(CultureInfo.InvariantCulture));
        // HDR
        m.SetOption("target-colorspace-hint", p.HdrToneMapping ? "auto" : "yes");
        m.SetOption("tone-mapping", "auto");
        // Audio
        m.SetOption("volume-max", Math.Clamp(p.MaxVolume, 100, 300).ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(p.AudioPassthrough)) m.SetOption("audio-spdif", p.AudioPassthrough);
        if (p.NormalizeVolume) m.SetOption("af", "lavfi=[dynaudnorm=f=250:g=31]");
        m.SetOption("audio-delay", (p.AudioDelayMs / 1000.0).ToString(CultureInfo.InvariantCulture));
        // Subtitles
        m.SetOption("sub-font-size", p.SubtitleSize.ToString(CultureInfo.InvariantCulture));
        m.SetOption("sub-color", p.SubtitleColor);
        m.SetOption("sub-border-color", p.SubtitleBorderColor);
        m.SetOption("sub-border-size", p.SubtitleBorderSize.ToString(CultureInfo.InvariantCulture));
        m.SetOption("sub-ass-override", p.SubtitleOverrideAssStyle ? "force" : "scale");
        m.SetOption("sub-auto", "no");
        m.SetOption("screenshot-directory", Paths.Ensure(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Flimmer")));
        m.SetOption("screenshot-template", "%F_%P");
        m.SetOption("speed", p.DefaultSpeed.ToString(CultureInfo.InvariantCulture));
        if (Environment.GetEnvironmentVariable("FLIMMER_SILENT") == "1") m.SetOption("ao", "null"); // tests: no sound
        foreach (var o in Core.Plugins.PluginRegistry.Of<Core.Plugins.PluginRegistry.MpvOption>())
        {
            try { m.SetOption(o.Name, o.Value); Log.Info($"mpv option from plugin {o.Owner}: {o.Name}={o.Value}"); }
            catch (Exception ex) { Log.Warn($"mpv option from plugin {o.Owner} ({o.Name}): {ex.Message}"); }
        }
        m.LogMessage += OnMpvLog;
        m.Initialize();
        m.RequestLogMessages("warn");

        m.ObserveDouble("time-pos");
        m.ObserveDouble("duration");
        m.ObserveFlag("pause");
        m.ObserveFlag("paused-for-cache");
        m.ObserveDouble("demuxer-cache-time");
        m.ObserveDouble("demuxer-cache-duration");
        m.ObserveDouble("volume");
        m.ObserveFlag("mute");
        m.ObserveFlag("eof-reached");
        m.PropertyChanged += OnProp;
        m.Event += OnMpvEvent;
    }

    private void OnProp(string name, object? v)
    {
        switch (name)
        {
            case "time-pos": _pos = v as double? ?? 0; break;
            case "duration": _dur = v as double? ?? 0; break;
            case "pause": _paused = v as bool? ?? false; Dispatcher.BeginInvoke(OnPauseChanged); break;
            case "paused-for-cache": _buffering = v as bool? ?? false; break;
            case "demuxer-cache-time": _cacheTime = v as double? ?? 0; break;
            case "demuxer-cache-duration": _cacheDur = v as double? ?? 0; break;
            case "volume": _volume = v as double? ?? 100; Dispatcher.BeginInvoke(UpdateVolumeUi); break;
            case "mute": _muted = v as bool? ?? false; Dispatcher.BeginInvoke(UpdateVolumeUi); break;
            case "eof-reached": if (v is true) { _eof = true; Dispatcher.BeginInvoke(OnEnded); } break;
        }
    }

    // ------------------------------------------------------------ mpv messages (diagnostics + decoder fallback)

    private readonly Dictionary<string, DateTime> _mpvLogSeen = new();
    private readonly Queue<DateTime> _decodeErrors = new();
    private int _mpvLogCount;
    private bool _hwFallbackDone;

    /// <summary>mpv event thread: writes mpv's warnings into the Flimmer log (deduplicated) and counts decoder errors.</summary>
    private void OnMpvLog(string prefix, string level, string text)
    {
        if (text.Length == 0) return;
        var now = DateTime.UtcNow;
        var decodeError = level is "error" or "fatal" && (prefix.StartsWith("ffmpeg/video") || prefix == "vd")
                          || text.Contains("Error while decoding", StringComparison.OrdinalIgnoreCase)
                          || text.Contains("hardware decoding failed", StringComparison.OrdinalIgnoreCase);
        lock (_mpvLogSeen)
        {
            var key = prefix + "|" + (text.Length > 80 ? text[..80] : text);
            if ((!_mpvLogSeen.TryGetValue(key, out var last) || (now - last).TotalSeconds >= 30) && _mpvLogCount < 300)
            {
                _mpvLogSeen[key] = now;
                _mpvLogCount++;
                Log.Warn($"mpv [{prefix}] {level}: {text}");
            }
            if (!decodeError) return;
            _decodeErrors.Enqueue(now);
            while (_decodeErrors.Count > 0 && (now - _decodeErrors.Peek()).TotalSeconds > 20) _decodeErrors.Dequeue();
            if (_decodeErrors.Count < 3 || _hwFallbackDone) return;
            _hwFallbackDone = true;
        }
        // several broken frames in a short time while the graphics card decodes: let the CPU decode this video instead
        Dispatcher.BeginInvoke(() =>
        {
            if (_mpv == null || _closing) return;
            var hw = _mpv.Get("hwdec-current") ?? "no";
            if (hw is "" or "no") { Log.Warn("decoder errors with software decoding (damaged data in the file or stream)"); return; }
            Log.Warn($"decoder errors with hardware decoding ({hw}): switching to software decoding");
            _mpv.Set("hwdec", "no");
        });
    }

    private void OnMpvEvent(Mpv.EventId id, int reason)
    {
        if (id == Mpv.EventId.FileLoaded) Dispatcher.BeginInvoke(OnFileLoaded);
        if (id == Mpv.EventId.EndFile && reason == 4) Dispatcher.BeginInvoke(() => ShowOsd(Loc.T("Player.Error")));
    }

    // ------------------------------------------------------------ loading

    private BaseItem Current => _entry?.Item ?? _queue[_index];

    private async Task LoadAsync(int index, long startTicks, int? audioIndex = null, int? subIndex = null)
    {
        if (_mpv == null) return;
        await ReportStopAsync();
        if (_mpv == null || _closing) return; // closed meanwhile (e.g. a newer start replaced this player)
        _index = index;
        _fileLoaded = false;
        _eof = false;
        _stopped = false;
        _pos = startTicks / (double)TimeSpan.TicksPerSecond;
        _dur = 0;
        _segments = new();
        _nextCountdown = -1;
        _nextCancelled = false;
        _introSkippedAuto = false;
        _watchedSec = 0;
        _sessionStartUtc = DateTime.UtcNow;
        _ui.NextCard.Visibility = Visibility.Collapsed;
        _ui.SkipButton.Visibility = Visibility.Collapsed;
        _ui.SegmentMarks.Children.Clear();
        var item = _queue[index];
        _ui.TitleText.Text = item.IsEpisode ? item.SeriesName : item.Name;
        _ui.SubtitleText.Text = item.IsEpisode ? $"{item.EpisodeLabel} · {item.Name}" : item.ProductionYear?.ToString() ?? "";
        Title = item.IsEpisode ? $"{item.SeriesName} {item.EpisodeLabel} – Flimmer" : $"{item.Name} – Flimmer";
        _ui.PrevButton.IsEnabled = index > 0;
        _ui.NextButton.IsEnabled = index < _queue.Count - 1;
        ShowBuffer(Loc.T("Player.Loading"));
        ShowControls();

        var prefetched = _prefetched;
        _prefetched = null;
        _prefetchStarted = false;
        var usePrefetch = prefetched != null && prefetched.Item.Id == item.Id && audioIndex == null && subIndex == null && startTicks == 0;
        try
        {
            _entry = usePrefetch ? prefetched! : await PlayerLauncher.ResolveAsync(item, audioIndex, subIndex, _maxBitrateOverride);
        }
        catch (Exception ex)
        {
            if (_closing) return;
            Log.Error("resolve", ex);
            Dialogs.Error(ex.Message);
            Close();
            return;
        }
        // the player was closed while the server was asked (slow line): nothing left to start
        if (_mpv == null || _closing) return;
        _queue[index] = _entry.Item;

        // Prebuffer: start paused, let mpv fill its cache, then start after StartDelaySeconds (not for local files)
        // (no waiting when the episode was already preloaded)
        var delay = _entry.IsLocal || usePrefetch || SyncControlled ? 0 : Math.Clamp(AppState.Prefs.StartDelaySeconds, 0, 120);
        _prebuffering = delay > 0;
        _prebufferUntil = DateTime.UtcNow.AddSeconds(delay);
        _prebufferTarget = delay;
        _mpv.Set("pause", true);
        _mpv.Set("start", startTicks > 0 ? (startTicks / (double)TimeSpan.TicksPerSecond).ToString("0.###", CultureInfo.InvariantCulture) : "none");
        if (usePrefetch)
        {
            Log.Info($"Next episode from preload: {_entry.Item.Name}");
            _mpv.Command("playlist-next", "force");
        }
        else
        {
            _mpv.Command("playlist-clear");
            _mpv.Command("loadfile", _entry.Url, "replace");
        }

        _ = LoadSegmentsAsync(_entry.Item.Id);
        LoadTrickplay();
        _tick.Start();
    }

    private void OnFileLoaded()
    {
        if (_mpv == null || _entry == null) return;
        _fileLoaded = true;
        foreach (var (url, title, lang) in _entry.ExternalSubs)
            _mpv.Command("sub-add", url, "auto", title ?? lang ?? "extern", lang ?? "");
        SelectTracks();
        _ui.VolumeSlider.Maximum = Math.Clamp(AppState.Prefs.MaxVolume, 100, 300);
        if (SyncControlled) HideBuffer(); // the group starts it (SyncPlay "Unpause")
        else if (!_prebuffering)
        {
            HideBuffer();
            _mpv.Set("pause", false);
        }
        _ = ReportStartAsync();
        MediaControls.Show("video", Current, !_paused);
    }

    private sealed record Track(long Id, string Type, string? Lang, string? Title, bool Selected, bool Forced, bool Default, bool External, string? Codec);

    private List<Track> Tracks()
    {
        var list = new List<Track>();
        if (_mpv == null) return list;
        var n = (int)_mpv.GetDouble("track-list/count");
        for (var i = 0; i < n; i++)
        {
            string P(string k) => _mpv.Get($"track-list/{i}/{k}") ?? "";
            list.Add(new Track(long.TryParse(P("id"), out var id) ? id : 0, P("type"), NullIfEmpty(P("lang")), NullIfEmpty(P("title")),
                P("selected") == "yes", P("forced") == "yes", P("default") == "yes", P("external") == "yes", NullIfEmpty(P("codec"))));
        }
        return list;
    }

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    private static bool LangMatch(string? trackLang, string pref)
    {
        if (string.IsNullOrEmpty(trackLang) || string.IsNullOrEmpty(pref)) return false;
        string N(string s) => s.ToLowerInvariant() switch
        {
            "de" or "deu" or "ger" => "ger", "en" or "eng" => "eng", "ja" or "jpn" => "jpn", "fr" or "fre" or "fra" => "fre",
            "es" or "spa" => "spa", "it" or "ita" => "ita", var x => x,
        };
        return N(trackLang) == N(pref);
    }

    /// <summary>Applies the preferred audio and subtitle language / subtitle mode.</summary>
    private void SelectTracks()
    {
        if (_mpv == null) return;
        var p = AppState.Prefs;
        var tracks = Tracks();
        var audio = tracks.Where(t => t.Type == "audio").ToList();
        var subs = tracks.Where(t => t.Type == "sub").ToList();
        var a = audio.FirstOrDefault(t => LangMatch(t.Lang, p.PreferredAudioLanguage)) ?? audio.FirstOrDefault(t => t.Selected) ?? audio.FirstOrDefault();
        if (a != null) _mpv.Set("aid", a.Id.ToString(CultureInfo.InvariantCulture));

        Track? s = null;
        var prefSubs = subs.Where(t => LangMatch(t.Lang, p.PreferredSubtitleLanguage)).ToList();
        switch (p.SubtitleMode)
        {
            case "none":
                break;
            case "forced":
                s = prefSubs.FirstOrDefault(t => t.Forced) ?? subs.FirstOrDefault(t => t.Forced);
                break;
            case "always":
                s = prefSubs.FirstOrDefault(t => !t.Forced) ?? prefSubs.FirstOrDefault() ?? subs.FirstOrDefault(t => t.Default) ?? subs.FirstOrDefault();
                break;
            default: // smart: subtitles only when the audio is not in the preferred subtitle language
                var audioIsPref = a != null && LangMatch(a.Lang, p.PreferredSubtitleLanguage);
                s = audioIsPref ? prefSubs.FirstOrDefault(t => t.Forced) : prefSubs.FirstOrDefault(t => !t.Forced) ?? prefSubs.FirstOrDefault();
                break;
        }
        _mpv.Set("sid", s != null ? s.Id.ToString(CultureInfo.InvariantCulture) : "no");
    }

    private async Task LoadSegmentsAsync(string itemId)
    {
        if (!AppState.IsOnline || AppState.Api == null) return;
        _segments = await AppState.Api.GetSegmentsAsync(itemId);
        DrawSegmentMarks();
    }

    private void DrawSegmentMarks()
    {
        _ui.SegmentMarks.Children.Clear();
        if (_dur <= 0) return;
        var w = _ui.SeekArea.ActualWidth;
        foreach (var s in _segments.Where(s => s.Type is "Intro" or "Outro" or "Recap"))
        {
            var x1 = s.StartTicks / (double)TimeSpan.TicksPerSecond / _dur * w;
            var x2 = s.EndTicks / (double)TimeSpan.TicksPerSecond / _dur * w;
            var r = new System.Windows.Shapes.Rectangle { Width = Math.Max(2, x2 - x1), Height = 5, Fill = new SolidColorBrush(Color.FromArgb(0x99, 0x00, 0xC8, 0xBE)) };
            Canvas.SetLeft(r, x1);
            Canvas.SetTop(r, 8.5);
            _ui.SegmentMarks.Children.Add(r);
        }
    }

    private void LoadTrickplay()
    {
        _trick = null;
        var item = _entry?.Item;
        if (item?.Trickplay == null || _entry?.MediaSourceId == null || !AppState.IsOnline) return;
        if (!item.Trickplay.TryGetValue(_entry.MediaSourceId, out var byWidth) && !item.Trickplay.TryGetValue(_entry.MediaSourceId.Replace("-", ""), out byWidth)) return;
        var best = byWidth.OrderBy(kv => Math.Abs(int.Parse(kv.Key, CultureInfo.InvariantCulture) - 320)).FirstOrDefault();
        if (best.Value == null) return;
        _trick = best.Value;
        _trickWidth = int.Parse(best.Key, CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------ periodic update

    private void OnTick()
    {
        if (_mpv == null || _closing) return;
        var now = DateTime.UtcNow;
        if (!_paused && !_buffering && _fileLoaded) _watchedSec += (now - _lastTickUtc).TotalSeconds;
        _lastTickUtc = now;

        if (_prebuffering && _fileLoaded)
        {
            // start when the wanted seconds of VIDEO are loaded (not just after waiting that long),
            // or when the whole file is in the buffer
            var have = Math.Max(0, _cacheTime - _pos);
            var wholeFile = _dur > 0 && _cacheTime >= _dur - 1;
            var left = Math.Max((_prebufferUntil - now).TotalSeconds, 0);
            if ((left <= 0 && have >= _prebufferTarget) || wholeFile)
            {
                _prebuffering = false;
                HideBuffer();
                _mpv.Set("pause", false);
            }
            else
            {
                ShowBuffer(string.Format(Loc.T("Player.Prebuffer"), Math.Round(Math.Min(have, _prebufferTarget)), _prebufferTarget));
            }
        }
        else if (_buffering) ShowBuffer(string.Format(Loc.T("Player.Buffering"), Math.Round(_cacheDur)));
        else if (_fileLoaded && !_prebuffering) HideBuffer();

        // read the buffer directly (property-change events for the cache are not sent reliably, e.g. while paused)
        if (_fileLoaded && _entry is { IsLocal: false })
        {
            var ct = _mpv.GetDouble("demuxer-cache-time", -1);
            if (ct < 0) ct = _mpv.GetDouble("demuxer-cache-state/cache-end", -1);
            if (ct >= 0) _cacheTime = ct;
            var cd = _mpv.GetDouble("demuxer-cache-duration", -1);
            if (cd >= 0) _cacheDur = cd;
        }

        if (_fileLoaded && !_paused && Math.Abs(_pos - _discordPos - (now - _discordAt).TotalSeconds) > 4)
        {
            _discordPos = _pos; _discordAt = now;
            _ = UpdateDiscordAsync();
        }
        else if (_paused) { _discordPos = _pos; _discordAt = now; }

        // diagnostics for buffer problems: one line every 15 s while streaming
        if (_fileLoaded && _entry is { IsLocal: false } && (now - _lastBufferLog).TotalSeconds >= 15)
        {
            _lastBufferLog = now;
            Log.Info($"buffer: pos {_pos:0} s, cache-time {_cacheTime:0} s, cache {_cacheDur:0} s, " +
                     $"speed {_mpv.GetDouble("cache-speed") / 1024:0} KB/s, waiting {_buffering}, paused {_paused}, method {(_entry.IsTranscode ? "transcode" : "direct")}, " +
                     $"conns {(StreamBooster.IsWrapped(_entry.Url) ? StreamBooster.ActiveConnections.ToString() : "1")}, " +
                     $"hw {_mpv.Get("hwdec-current") ?? "-"}, dropped {_mpv.Get("frame-drop-count") ?? "-"}/{_mpv.Get("decoder-frame-drop-count") ?? "-"}, late {_mpv.Get("vo-delayed-frame-count") ?? "-"}");
        }

        // seek bar
        var w = _ui.SeekArea.ActualWidth;
        if (_dur > 0 && !_dragging)
        {
            var frac = Math.Clamp(_pos / _dur, 0, 1);
            _ui.PlayedBar.Width = frac * w;
            _ui.Thumb.Margin = new Thickness(frac * w - 7, 0, 0, 0);
            _ui.BufferBar.Width = Math.Clamp(Math.Max(_cacheTime, _pos) / _dur, 0, 1) * w;
            if (_ui.SegmentMarks.Children.Count == 0 && _segments.Count > 0) DrawSegmentMarks();

            // whole episode in the buffer → start loading the next one
            if (!_prefetchStarted && AppState.Prefs.PrefetchNextEpisode && _fileLoaded && !_prebuffering
                && _index < _queue.Count - 1 && _entry is { IsLocal: false } && _cacheTime >= _dur - 1)
            {
                _prefetchStarted = true;
                _ = PrefetchNextAsync();
            }
        }
        _ui.TimeText.Text = $"{Fmt(_pos)} / {Fmt(_dur)}";
        if (_dur > 0)
        {
            var speed = _mpv.GetDouble("speed", 1);
            _ui.EndsText.Text = string.Format(Loc.T("Details.EndsAt"), DateTime.Now.AddSeconds((_dur - _pos) / Math.Max(0.1, speed)).ToString("HH:mm"));
        }

        UpdateSegments();
        if (_ui.StatsBox.Visibility == Visibility.Visible) UpdateStats();

        if ((now - _lastReport).TotalSeconds >= 10 && _fileLoaded && !_paused)
        {
            _lastReport = now;
            _ = ReportProgressAsync("timeupdate");
        }
    }

    private bool _dragging;

    private async Task PrefetchNextAsync()
    {
        try
        {
            var next = _queue[_index + 1];
            var entry = await PlayerLauncher.ResolveAsync(next);
            if (_closing || _mpv == null || !_prefetchStarted) return;
            if (entry.IsLocal) return; // downloaded: starts instantly anyway
            _prefetched = entry;
            _mpv.Command("loadfile", entry.Url, "append");
            Log.Info($"Preloading next episode: {next.Name}");
            if (_ui.BottomBar.Visibility == Visibility.Visible) ShowOsd(Loc.T("Player.Preloading"));
        }
        catch (Exception ex) { Log.Warn("prefetch: " + ex.Message); }
    }

    private void UpdateSegments()
    {
        if (_dur <= 0) return;
        var p = AppState.Prefs;
        var posTicks = (long)(_pos * TimeSpan.TicksPerSecond);
        var seg = _segments.FirstOrDefault(s => posTicks >= s.StartTicks && posTicks < s.EndTicks - TimeSpan.TicksPerSecond && s.Type is "Intro" or "Recap" or "Outro" or "Preview");
        var hasNext = _index < _queue.Count - 1;

        // Intro / recap
        if (seg is { Type: "Intro" or "Recap" or "Preview" })
        {
            if (p.IntroMode == "auto" && !_introSkippedAuto)
            {
                _introSkippedAuto = true;
                SkipSegment();
                ShowOsd(Loc.T("Player.IntroSkipped"));
            }
            else if (p.IntroMode != "off")
            {
                _ui.SkipButton.Content = seg.Type == "Recap" ? Loc.T("Player.SkipRecap") : seg.Type == "Preview" ? Loc.T("Player.SkipPreview") : Loc.T("Player.SkipIntro");
                _ui.SkipButton.Tag = seg;
                _ui.SkipButton.Visibility = Visibility.Visible;
            }
        }
        else if (_ui.SkipButton.Tag is MediaSegment { Type: not "Outro" })
        {
            _ui.SkipButton.Visibility = Visibility.Collapsed;
            _ui.SkipButton.Tag = null;
        }

        // Credits / next episode
        var inOutro = seg is { Type: "Outro" } || (!_segments.Any(s => s.Type == "Outro") && _dur - _pos <= 25 && _dur > 300);
        if (inOutro && hasNext && p.AutoPlayNext && !_nextCancelled)
        {
            if (_nextCountdown < 0)
            {
                _nextCountdown = Math.Max(1, p.NextCountdownSeconds) * 4; // ticks of 250 ms
                var next = Items.Decorate(_queue[_index + 1]);
                _ui.NextTitle.Text = $"{next.EpisodeLabel} · {next.Name}";
                Img.SetUrl(_ui.NextImage, next.ThumbUrl);
                _ui.NextCard.Visibility = Visibility.Visible;
                _ui.SkipButton.Visibility = Visibility.Collapsed;
                if (p.CreditsMode == "auto") { PlayNext(user: false); return; }
            }
            if (!_paused) _nextCountdown--;
            _ui.NextCountdown.Text = string.Format(Loc.T("Player.NextIn"), Math.Ceiling(_nextCountdown / 4.0));
            if (_nextCountdown <= 0) PlayNext(user: false);
        }
        else if (inOutro && seg is { Type: "Outro" } && p.CreditsMode != "off" && !hasNext)
        {
            _ui.SkipButton.Content = Loc.T("Player.SkipCredits");
            _ui.SkipButton.Tag = seg;
            _ui.SkipButton.Visibility = Visibility.Visible;
        }
        else if (!inOutro && _nextCountdown >= 0)
        {
            _nextCountdown = -1;
            _ui.NextCard.Visibility = Visibility.Collapsed;
        }
    }

    public void SkipSegment()
    {
        if (_ui.SkipButton.Tag is MediaSegment s)
        {
            if (s.Type == "Outro" && _index < _queue.Count - 1) { PlayNext(user: true); return; }
            _mpv?.Command("seek", (s.EndTicks / (double)TimeSpan.TicksPerSecond).ToString("0.###", CultureInfo.InvariantCulture), "absolute");
        }
        _ui.SkipButton.Visibility = Visibility.Collapsed;
        _ui.SkipButton.Tag = null;
    }

    public void CancelNextCountdown()
    {
        _nextCancelled = true;
        _nextCountdown = -1;
        _ui.NextCard.Visibility = Visibility.Collapsed;
    }

    private void UpdateStats()
    {
        if (_mpv == null) return;
        string G(string n) => _mpv.Get(n) ?? "-";
        var vbr = _mpv.GetDouble("video-bitrate") / 1_000_000;
        var abr = _mpv.GetDouble("audio-bitrate") / 1000;
        _ui.StatsText.Text =
            $"{Loc.T("Stats.Method")}: {(_entry?.IsLocal == true ? Loc.T("Stats.Local") : _entry?.IsTranscode == true ? "Transcode" : "Direct Play")}\n" +
            $"Video: {G("video-codec")}  {G("width")}x{G("height")}  {_mpv.GetDouble("estimated-vf-fps"):0.00} fps\n" +
            $"HW: {G("hwdec-current")}   VO: {G("current-vo")}\n" +
            $"Video-Bitrate: {vbr:0.0} Mbit/s   Audio: {G("audio-codec-name")} {abr:0} kbit/s\n" +
            $"{Loc.T("Stats.Dropped")}: {G("frame-drop-count")} / {G("decoder-frame-drop-count")}\n" +
            $"{Loc.T("Stats.Cache")}: {_cacheDur:0} s  ({_mpv.GetDouble("cache-speed") / 1024 / 1024 * 8:0.0} Mbit/s)\n" +
            $"Colors: {G("video-params/primaries")} {G("video-params/gamma")}" +
            (_prefetched != null ? $"\n{Loc.T("Player.Preloading")}: {_prefetched.Item.Name}" : "");
    }

    private static string Fmt(double s)
    {
        if (double.IsNaN(s) || s < 0) s = 0;
        var t = TimeSpan.FromSeconds(s);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    // ------------------------------------------------------------ playback control

    private void OnPauseChanged()
    {
        MediaControls.SetPlaying(!_paused, "video");
        _ui.PlayPause.Content = _paused ? "\uE768" : "\uE769";
        if (_win.TaskbarItemInfo?.ThumbButtonInfos.Count == 3)
        {
            _win.TaskbarItemInfo.ThumbButtonInfos[1].Description = _paused ? Loc.T("Player.Play") : Loc.T("Player.Pause");
            _win.TaskbarItemInfo.ThumbButtonInfos[1].ImageSource = Glyph(_paused ? "\uE768" : "\uE769");
        }
        if (_fileLoaded && !_prebuffering) _ = ReportProgressAsync(_paused ? "pause" : "unpause");
        if (_paused) ShowControls(); else _hide.Start();
        Power.KeepAwake(!_paused);
        _ = UpdateDiscordAsync();
    }

    public void TogglePause()
    {
        if (_mpv == null) return;
        if (SyncControlled && SyncPlay.InGroup)
        {
            _ = _paused ? SyncPlay.RequestUnpauseAsync() : SyncPlay.RequestPauseAsync();
            return;
        }
        if (_prebuffering)
        {
            _prebuffering = false;
            HideBuffer();
            _mpv.Set("pause", false);
            return;
        }
        if (_eof) { _mpv.Command("seek", "0", "absolute"); _eof = false; }
        _mpv.Set("pause", !_paused);
    }

    public void SeekRelative(double sec)
    {
        if (SyncControlled && SyncPlay.InGroup)
        {
            _ = SyncPlay.RequestSeekAsync(_pos + sec);
            ShowOsd((sec > 0 ? "+" : "") + sec + " s");
            return;
        }
        _mpv?.Command("seek", sec.ToString(CultureInfo.InvariantCulture), "relative");
        ShowOsd((sec > 0 ? "+" : "") + sec + " s");
        _lastReport = DateTime.MinValue;
    }

    public void PreviewSeek(double frac, bool dragging)
    {
        if (_dur <= 0) return;
        _dragging = dragging;
        var w = _ui.SeekArea.ActualWidth;
        _ui.PlayedBar.Width = frac * w;
        _ui.Thumb.Margin = new Thickness(frac * w - 7, 0, 0, 0);
        if (!dragging && SyncControlled && SyncPlay.InGroup)
        {
            _ = SyncPlay.RequestSeekAsync(frac * _dur);
            _ui.PreviewBox.Visibility = Visibility.Collapsed;
        }
        else if (!dragging)
        {
            _mpv?.Command("seek", (frac * _dur).ToString("0.###", CultureInfo.InvariantCulture), "absolute");
            _lastReport = DateTime.MinValue;
            _ui.PreviewBox.Visibility = Visibility.Collapsed;
        }
    }

    public async void ShowPreview(double frac, double x)
    {
        if (_dur <= 0) return;
        var sec = frac * _dur;
        _ui.PreviewTime.Text = Fmt(sec);
        _ui.PreviewBox.Visibility = Visibility.Visible;
        _ui.PreviewImage.Visibility = _trick != null ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetLeft(_ui.PreviewBox, Math.Clamp(x - 121, 0, Math.Max(0, _ui.SeekArea.ActualWidth - 242)));
        if (_trick == null || AppState.Api == null || _entry?.MediaSourceId == null) return;
        var t = _trick;
        var idx = (int)(sec * 1000 / Math.Max(1, t.Interval));
        idx = Math.Min(idx, Math.Max(0, t.ThumbnailCount - 1));
        var per = t.TileWidth * t.TileHeight;
        var sheet = idx / per;
        var within = idx % per;
        var url = AppState.Api.TrickplayTileUrl(_entry.Item.Id, _trickWidth, sheet, _entry.MediaSourceId);
        var bmp = await ImageCache.GetAsync(url);
        if (bmp == null) return;
        var cx = within % t.TileWidth * t.Width;
        var cy = within / t.TileWidth * t.Height;
        if (cx + t.Width > bmp.PixelWidth || cy + t.Height > bmp.PixelHeight) return;
        _ui.PreviewImage.Source = new CroppedBitmap(bmp, new Int32Rect(cx, cy, t.Width, t.Height));
    }

    public void SetVolume(double v, bool fromSlider = false)
    {
        if (_mpv == null) return;
        v = Math.Clamp(v, 0, _ui.VolumeSlider.Maximum);
        _mpv.Set("volume", v);
        if (_muted && v > 0) _mpv.Set("mute", false);
        if (!fromSlider) ShowOsd($"{Loc.T("Player.Volume")} {Math.Round(v)}%");
    }

    public void ToggleMute()
    {
        _mpv?.Set("mute", !_muted);
        ShowOsd(!_muted ? Loc.T("Player.Muted") : $"{Loc.T("Player.Volume")} {Math.Round(_volume)}%");
    }

    private bool _updatingVolume;

    private void UpdateVolumeUi()
    {
        if (_updatingVolume) return;
        _updatingVolume = true;
        _ui.VolumeSlider.Value = _volume;
        _ui.MuteButton.Content = _muted || _volume == 0 ? "\uE74F" : _volume < 50 ? "\uE993" : "\uE767";
        _updatingVolume = false;
    }

    public void OnWheel(int delta)
    {
        OnUserActivity();
        if (AppState.Prefs.WheelVolume) SetVolume(_volume + (delta > 0 ? 5 : -5));
        else SeekRelative(delta > 0 ? 10 : -10);
    }

    public void OnVideoClick(int clickCount)
    {
        OnUserActivity();
        if (clickCount == 1) _clickTimer.Start();
        else _clickTimer.Stop();
    }

    public void PlayNext(bool user)
    {
        if (_index >= _queue.Count - 1) { Close(); return; }
        if (user) _autoAdvanced = 0;
        else
        {
            _autoAdvanced++;
            var limit = AppState.Prefs.StillWatchingAfter;
            if (limit > 0 && _autoAdvanced >= limit)
            {
                _mpv?.Set("pause", true);
                if (!StillWatchingDialogAsk()) { Close(); return; }
                _autoAdvanced = 0;
            }
        }
        _ = LoadAsync(_index + 1, 0);
    }

    private bool StillWatchingDialogAsk() => Views.StillWatchingDialog.Ask(_ui);

    public void PlayPrevious()
    {
        if (_pos > 10 || _index == 0) { _mpv?.Command("seek", "0", "absolute"); return; }
        _ = LoadAsync(_index - 1, 0);
    }

    // ------------------------------------------------------------ watching together

    /// <summary>Chat of the SyncPlay group at the right edge (key C).</summary>
    public void ToggleChat()
    {
        if (_chat == null)
        {
            _chat = new Views.ChatPanel { Width = 320, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 60, 12, 110) };
            Children.Add(_chat);
            return;
        }
        _chat.Visibility = _chat.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (_chat.Visibility == Visibility.Visible) _chat.FocusInput();
    }

    private void OnSyncChat(ChatMessage m)
    {
        if (m.UserId == AppState.User?.Id) return;
        Dispatcher.BeginInvoke(() => { if (_chat?.Visibility != Visibility.Visible) ShowOsd($"{m.UserName}: {(m.Text.Length > 80 ? m.Text[..80] + "…" : m.Text)}"); });
    }

    private void OnSyncNotice(string text) => Dispatcher.BeginInvoke(() => ShowOsd(text));

    /// <summary>Commands from another Jellyfin app (remote control).</summary>
    public void RemotePlaystate(string command, long? seekTicks)
    {
        switch (command)
        {
            case "Stop": Close(); break;
            case "Pause": if (!_paused) TogglePause(); break;
            case "Unpause": if (_paused) TogglePause(); break;
            case "PlayPause": TogglePause(); break;
            case "NextTrack": if (_index < _queue.Count - 1) PlayNext(user: true); break;
            case "PreviousTrack": PlayPrevious(); break;
            case "Seek" when seekTicks is long t:
                if (SyncControlled && SyncPlay.InGroup) _ = SyncPlay.RequestSeekAsync(t / (double)TimeSpan.TicksPerSecond);
                else SyncSeek(t / (double)TimeSpan.TicksPerSecond);
                break;
        }
    }

    private void OnEnded()
    {
        if (!_eof || _closing) return;
        _ = ReportStopAsync();
        if (SyncControlled && SyncPlay.InGroup) { SyncPlay.OnTargetEnded(); ShowControls(); return; }
        if (_index < _queue.Count - 1 && AppState.Prefs.AutoPlayNext && !_nextCancelled) PlayNext(user: false);
        else ShowControls();
    }

    // ------------------------------------------------------------ menus

    private ContextMenu Menu(FrameworkElement target)
    {
        var m = new ContextMenu { PlacementTarget = target, Placement = System.Windows.Controls.Primitives.PlacementMode.Top, FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI") };
        m.Closed += (_, _) => _ui.Activate();
        return m;
    }

    private static MenuItem Item(string header, bool check, Action run)
    {
        var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = check };
        mi.Click += (_, _) => run();
        return mi;
    }

    public void ShowAudioMenu(FrameworkElement target)
    {
        if (_mpv == null) return;
        var m = Menu(target);
        if (_entry?.IsTranscode == true && _entry.Source != null)
        {
            // transcoded streams carry only one audio track: switching reloads with another index
            foreach (var s in _entry.Source.MediaStreams.Where(s => s.Type == "Audio"))
            {
                var idx = s.Index;
                m.Items.Add(Item(s.DisplayTitle ?? s.Language ?? $"#{idx}", false, () => _ = LoadAsync(_index, (long)(_pos * TimeSpan.TicksPerSecond), audioIndex: idx)));
            }
        }
        else
        {
            foreach (var t in Tracks().Where(t => t.Type == "audio"))
            {
                var id = t.Id;
                m.Items.Add(Item(TrackLabel(t), t.Selected, () => _mpv.Set("aid", id.ToString(CultureInfo.InvariantCulture))));
            }
        }
        m.IsOpen = true;
    }

    public void ShowSubtitleMenu(FrameworkElement target)
    {
        if (_mpv == null) return;
        var m = Menu(target);
        var tracks = Tracks().Where(t => t.Type == "sub").ToList();
        m.Items.Add(Item(Loc.T("Player.SubsOff"), tracks.All(t => !t.Selected), () => _mpv.Set("sid", "no")));
        foreach (var t in tracks)
        {
            var id = t.Id;
            m.Items.Add(Item(TrackLabel(t), t.Selected, () => _mpv.Set("sid", id.ToString(CultureInfo.InvariantCulture))));
        }
        m.Items.Add(new Separator());
        var delay = _mpv.GetDouble("sub-delay");
        m.Items.Add(Item($"{Loc.T("Player.SubDelay")}: {delay:+0.0;-0.0;0.0} s  (Z / X)", false, () => { }));
        m.Items.Add(Item(Loc.T("Player.SubBigger"), false, () => _mpv.Command("add", "sub-scale", "0.1")));
        m.Items.Add(Item(Loc.T("Player.SubSmaller"), false, () => _mpv.Command("add", "sub-scale", "-0.1")));
        if (AppState.IsOnline && AppState.Api != null && _entry != null && !_entry.IsLocal)
            m.Items.Add(Item(Loc.T("Player.SubSearch"), false, () => _ = SearchSubtitlesAsync()));
        m.IsOpen = true;
    }

    private static string TrackLabel(Track t)
    {
        var parts = new List<string?> { t.Title, t.Lang?.ToUpperInvariant(), t.Codec?.ToUpperInvariant() };
        if (t.Forced) parts.Add("forced");
        if (t.External) parts.Add("extern");
        var s = string.Join(" · ", parts.Where(x => !string.IsNullOrEmpty(x)).Distinct());
        return s.Length > 0 ? s : $"#{t.Id}";
    }

    public void ShowSettingsMenu(FrameworkElement target)
    {
        if (_mpv == null) return;
        var m = Menu(target);
        var speedMenu = new MenuItem { Header = $"{Loc.T("Player.Speed")}: {_mpv.GetDouble("speed", 1):0.##}x" };
        foreach (var s in new[] { 0.5, 0.75, 1.0, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0 })
        {
            var v = s;
            speedMenu.Items.Add(Item($"{v:0.##}x", Math.Abs(_mpv.GetDouble("speed", 1) - v) < 0.01, () => { _mpv.Set("speed", v); ShowOsd($"{v:0.##}x"); }));
        }
        m.Items.Add(speedMenu);

        if (_entry is { IsLocal: false })
        {
            var q = new MenuItem { Header = Loc.T("Player.Quality") };
            foreach (var (label, br) in new (string, long?)[] { (Loc.T("Player.QualityAuto"), null), ("40 Mbit/s", 40_000_000), ("20 Mbit/s", 20_000_000), ("10 Mbit/s", 10_000_000), ("4 Mbit/s", 4_000_000), ("1,5 Mbit/s", 1_500_000) })
            {
                var b = br;
                q.Items.Add(Item(label, _maxBitrateOverride == b, () =>
                {
                    _maxBitrateOverride = b;
                    _ = LoadAsync(_index, (long)(_pos * TimeSpan.TicksPerSecond));
                }));
            }
            m.Items.Add(q);
        }

        var aspect = new MenuItem { Header = Loc.T("Player.Aspect") };
        foreach (var (label, val) in new[] { (Loc.T("Player.AspectAuto"), "no"), ("16:9", "16:9"), ("4:3", "4:3"), ("21:9", "2.33"), (Loc.T("Player.Zoom"), "zoom") })
        {
            var v = val;
            aspect.Items.Add(Item(label, false, () =>
            {
                if (v == "zoom") { _mpv.Set("panscan", 1.0); }
                else { _mpv.Set("panscan", 0.0); _mpv.Set("video-aspect-override", v == "no" ? "-1" : v); }
            }));
        }
        m.Items.Add(aspect);

        var ad = _mpv.GetDouble("audio-delay");
        var audioDelay = new MenuItem { Header = $"{Loc.T("Player.AudioDelay")}: {ad * 1000:+0;-0;0} ms" };
        audioDelay.Items.Add(Item("+100 ms", false, () => _mpv.Command("add", "audio-delay", "0.1")));
        audioDelay.Items.Add(Item("-100 ms", false, () => _mpv.Command("add", "audio-delay", "-0.1")));
        audioDelay.Items.Add(Item(Loc.T("Common.Reset"), false, () => _mpv.Set("audio-delay", 0.0)));
        m.Items.Add(audioDelay);

        m.Items.Add(Item(Loc.T("Player.Stats") + " (I)", _ui.StatsBox.Visibility == Visibility.Visible, ToggleStats));
        m.Items.Add(Item(Loc.T("Player.Screenshot") + " (S)", false, Screenshot));
        m.IsOpen = true;
    }

    private async Task SearchSubtitlesAsync()
    {
        try
        {
            var api = AppState.Api!;
            var lang = string.IsNullOrEmpty(AppState.Prefs.PreferredSubtitleLanguage) ? "ger" : AppState.Prefs.PreferredSubtitleLanguage;
            var results = await api.GetAsync<List<System.Text.Json.Nodes.JsonObject>>($"/Items/{Current.Id}/RemoteSearch/Subtitles/{lang}");
            if (results.Count == 0) { ShowOsd(Loc.T("Player.SubSearchNone")); return; }
            var m = Menu(_ui.SubButton);
            foreach (var r in results.Take(15))
            {
                var id = r["Id"]?.ToString();
                var name = r["Name"]?.ToString() ?? id;
                if (id == null) continue;
                m.Items.Add(Item(name!, false, async () =>
                {
                    try
                    {
                        await api.PostAsync($"/Items/{Current.Id}/RemoteSearch/Subtitles/{Uri.EscapeDataString(id)}");
                        ShowOsd(Loc.T("Player.SubDownloaded"));
                        await LoadAsync(_index, (long)(_pos * TimeSpan.TicksPerSecond));
                    }
                    catch (Exception ex) { ShowOsd(ex.Message); }
                }));
            }
            m.IsOpen = true;
        }
        catch (Exception ex) { ShowOsd(ex.Message); }
    }

    private void ToggleStats() => _ui.StatsBox.Visibility = _ui.StatsBox.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void Screenshot()
    {
        _mpv?.Command("screenshot", "subtitles");
        ShowOsd(Loc.T("Player.ScreenshotSaved"));
    }

    /// <summary>F9 while a picture glitch is visible: writes the moment, all playback counters and the decoded frame into the logs folder.
    /// A clean frame file while the screen showed blocks means the error is in the display path, a broken one means in the data or the decoder.</summary>
    private void ReportGlitch()
    {
        if (_mpv == null || _entry == null) return;
        string G(string n) => _mpv.Get(n) ?? "-";
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        var frame = Path.Combine(Paths.Logs, $"glitch-{stamp}.png");
        Log.Warn($"GLITCH reported (F9): {Current.SeriesName} {Current.EpisodeLabel} {Current.Name} at {_pos.ToString("0.000", CultureInfo.InvariantCulture)} s; " +
                 $"method {(_entry.IsLocal ? "local" : _entry.IsTranscode ? "transcode" : "direct")}, hw {G("hwdec-current")}, codec {G("video-codec")} {G("width")}x{G("height")} {G("video-params/pixelformat")}, " +
                 $"cache {_cacheDur:0} s, speed {_mpv.GetDouble("cache-speed") / 1024:0} KB/s, waiting {_buffering}, dropped {G("frame-drop-count")}/{G("decoder-frame-drop-count")}, " +
                 $"late {G("vo-delayed-frame-count")}, avsync {G("avsync")}, display {G("display-fps")} Hz, fullscreen {_fullscreen}, frame {Path.GetFileName(frame)}");
        try { _mpv.Command("screenshot-to-file", frame, "video"); }
        catch (Exception ex) { Log.Warn("glitch frame: " + ex.Message); }
        ShowOsd(Loc.T("Player.GlitchNoted"));
    }

    // ------------------------------------------------------------ keyboard

    public static readonly Dictionary<string, Key> DefaultKeys = new()
    {
        ["PlayPause"] = Key.Space, ["SeekBack"] = Key.Left, ["SeekForward"] = Key.Right, ["VolumeUp"] = Key.Up, ["VolumeDown"] = Key.Down,
        ["Mute"] = Key.M, ["Fullscreen"] = Key.F, ["Next"] = Key.N, ["Previous"] = Key.P, ["CycleSubs"] = Key.C, ["CycleAudio"] = Key.A,
        ["SpeedUp"] = Key.OemPeriod, ["SpeedDown"] = Key.OemComma, ["Screenshot"] = Key.S, ["Stats"] = Key.I, ["SubDelayMinus"] = Key.Z,
        ["SubDelayPlus"] = Key.X, ["Pip"] = Key.T, ["SkipIntro"] = Key.Enter,
    };

    public static Key KeyFor(string action) =>
        AppState.Prefs.KeyBindings.TryGetValue(action, out var s) && Enum.TryParse<Key>(s, out var k) ? k : DefaultKeys[action];

    public void OnKey(KeyEventArgs e)
    {
        OnUserActivity();
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        string? action = DefaultKeys.Keys.FirstOrDefault(a => KeyFor(a) == key);
        if (key == Key.Escape)
        {
            if (_pip) TogglePip();
            else if (_fullscreen) ToggleFullscreen();
            else Close();
            e.Handled = true;
            return;
        }
        if (key is Key.K or Key.MediaPlayPause) action = "PlayPause";
        if (key == Key.C && SyncControlled && SyncPlay.InGroup) { ToggleChat(); e.Handled = true; return; }
        if (key == Key.J) action = "SeekBack";
        if (key == Key.L) action = "SeekForward";
        if (key == Key.MediaNextTrack) action = "Next";
        if (key == Key.MediaPreviousTrack) action = "Previous";
        if (key == Key.BrowserBack) { Close(); e.Handled = true; return; }
        if (key == Key.F11) action = "Fullscreen";
        if (key == Key.F9) { ReportGlitch(); e.Handled = true; return; }
        if (action == "SkipIntro" && _ui.SkipButton.Visibility != Visibility.Visible && _ui.NextCard.Visibility != Visibility.Visible) action = null;
        if (action == null) return;
        e.Handled = true;
        switch (action)
        {
            case "PlayPause": TogglePause(); break;
            case "SeekBack": SeekRelative(Keyboard.Modifiers == ModifierKeys.Shift ? -60 : -10); break;
            case "SeekForward": SeekRelative(Keyboard.Modifiers == ModifierKeys.Shift ? 60 : 10); break;
            case "VolumeUp": SetVolume(_volume + 5); break;
            case "VolumeDown": SetVolume(_volume - 5); break;
            case "Mute": ToggleMute(); break;
            case "Fullscreen": ToggleFullscreen(); break;
            case "Next": PlayNext(user: true); break;
            case "Previous": PlayPrevious(); break;
            case "CycleSubs": _mpv?.Command("cycle", "sid"); ShowOsd(Loc.T("Player.Subtitles") + ": " + (_mpv?.Get("current-tracks/sub/lang") ?? Loc.T("Player.SubsOff"))); break;
            case "CycleAudio": _mpv?.Command("cycle", "aid"); ShowOsd(Loc.T("Player.Audio") + ": " + (_mpv?.Get("current-tracks/audio/lang") ?? "")); break;
            case "SpeedUp": _mpv?.Command("add", "speed", "0.25"); ShowOsd($"{_mpv?.GetDouble("speed", 1):0.##}x"); break;
            case "SpeedDown": _mpv?.Command("add", "speed", "-0.25"); ShowOsd($"{_mpv?.GetDouble("speed", 1):0.##}x"); break;
            case "Screenshot": Screenshot(); break;
            case "Stats": ToggleStats(); break;
            case "SubDelayMinus": _mpv?.Command("add", "sub-delay", "-0.1"); ShowOsd($"{Loc.T("Player.SubDelay")}: {_mpv?.GetDouble("sub-delay"):+0.0;-0.0;0.0} s"); break;
            case "SubDelayPlus": _mpv?.Command("add", "sub-delay", "0.1"); ShowOsd($"{Loc.T("Player.SubDelay")}: {_mpv?.GetDouble("sub-delay"):+0.0;-0.0;0.0} s"); break;
            case "Pip": TogglePip(); break;
            case "SkipIntro":
                if (_ui.NextCard.Visibility == Visibility.Visible) PlayNext(user: true); else SkipSegment();
                break;
        }
    }

    // ------------------------------------------------------------ window modes

    public void ToggleFullscreen()
    {
        if (_pip) TogglePip();
        _fullscreen = !_fullscreen;
        _win.SetFullscreen(_fullscreen);
        _ui.FullscreenButton.Content = _fullscreen ? "\uE73F" : "\uE740";
        Dispatcher.BeginInvoke(SyncOverlay, DispatcherPriority.Background);
    }

    /// <summary>Mini player in the corner of the main window; the pages behind stay usable.</summary>
    public void TogglePip()
    {
        _pip = !_pip;
        if (_pip && _fullscreen) { _fullscreen = false; _win.SetFullscreen(false); _ui.FullscreenButton.Content = "\uE740"; }
        _win.SetPlayerMini(_pip);
        _ui.PipButton.Content = _pip ? "\uE740" : "\uE8A7";
        _ui.TopBar.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(SyncOverlay, DispatcherPriority.Background);
    }

    public bool IsMini => _pip;

    private void OnWindowMoved(object? s, EventArgs e)
    {
        if (_win.WindowState == WindowState.Minimized && !_paused && _ui != null) { } // keeps playing (sound) while minimized
        SyncOverlay();
    }

    /// <summary>Keeps the overlay window exactly on top of the video area.</summary>
    private void SyncOverlay()
    {
        if (_ui == null || !IsLoaded || _closing) return;
        if (_win.WindowState == WindowState.Minimized) return;
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget == null) return;
        var topLeft = _host.PointToScreen(new Point(0, 0));
        var m = src.CompositionTarget.TransformFromDevice;
        var tl = m.Transform(topLeft);
        _ui.Left = tl.X;
        _ui.Top = tl.Y;
        _ui.Width = Math.Max(100, _host.ActualWidth);
        _ui.Height = Math.Max(80, _host.ActualHeight);
        var compact = _ui.Width < 700;
        _ui.TitleText.FontSize = compact ? 14 : 20;
        var full = compact ? Visibility.Collapsed : Visibility.Visible;
        foreach (var fe in new FrameworkElement[] { _ui.VolumeSlider, _ui.EndsText, _ui.Back10Button, _ui.Fwd30Button, _ui.PrevButton, _ui.AudioButton, _ui.SettingsButton, _ui.SubtitleText })
            fe.Visibility = full;
        Dispatcher.BeginInvoke(DrawSegmentMarks, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------ recording hooks (UiScript, test profiles only)

    /// <summary>The current video frame (with subtitles) as PNG.</summary>
    internal bool CaptureFrame(string path)
    {
        if (_mpv == null) return false;
        try { _mpv.Command("screenshot-to-file", path, "subtitles"); }
        catch (Exception ex) { Log.Warn("capture frame: " + ex.Message); return false; }
        return File.Exists(path);
    }

    /// <summary>Where the video sits inside the given element.</summary>
    internal Rect VideoRect(FrameworkElement root) =>
        _host.TransformToAncestor(root).TransformBounds(new Rect(0, 0, _host.ActualWidth, _host.ActualHeight));

    /// <summary>Writes the next seconds from the buffer into a file (a real clip of what plays, without re-downloading).</summary>
    internal void DumpClip(double seconds, string path)
    {
        var ci = CultureInfo.InvariantCulture;
        _mpv?.Command("dump-cache", _pos.ToString("0.###", ci), (_pos + seconds).ToString("0.###", ci), path);
    }

    internal void ScriptShowControls() => OnUserActivity();
    internal double ScriptPos() => _mpv?.GetDouble("time-pos") ?? -1;

    /// <summary>Test hook: the address mpv plays from.</summary>
    internal string? ScriptUrl() => _entry?.Url;

    /// <summary>Test hook: hides or shows the controls window above the video (to measure its effect on smoothness).</summary>
    internal void ScriptOverlay(bool on) { if (on) _ui.Show(); else _ui.Hide(); }

    /// <summary>Test hook: frame timing counters of mpv into the log.</summary>
    internal void ScriptStats()
    {
        if (_mpv == null) return;
        string G(string n) => _mpv.Get(n) ?? "-";
        Log.Info($"stats: hw {G("hwdec-current")}, vo {G("current-vo")}, gpu {G("gpu-api")}, codec {G("video-codec")}, {G("width")}x{G("height")}, " +
                 $"fps {G("container-fps")}/{G("estimated-vf-fps")}, display {G("display-fps")} Hz, dropped {G("frame-drop-count")}/{G("decoder-frame-drop-count")}, " +
                 $"late {G("vo-delayed-frame-count")}, mistimed {G("mistimed-frame-count")}, avsync {G("avsync")}, sync {G("video-sync")}, deint {G("deinterlace-active")}");
    }

    // ------------------------------------------------------------ show / hide controls, OSD

    public void OnUserActivity()
    {
        _autoAdvanced = 0;
        ShowControls();
    }

    private void ShowControls()
    {
        if (_ui == null) return;
        _ui.TopBar.Visibility = Visibility.Visible;
        _ui.BottomBar.Visibility = Visibility.Visible;
        _ui.Cursor = null;
        _hide.Stop();
        if (!_paused) _hide.Start();
    }

    private void HideControls()
    {
        _hide.Stop();
        if (_paused || _ui.IsMouseOverBottomBar()) return;
        _ui.TopBar.Visibility = Visibility.Collapsed;
        _ui.BottomBar.Visibility = Visibility.Collapsed;
        _ui.Cursor = Cursors.None;
    }

    private void ShowBuffer(string text)
    {
        _ui.BufferText.Text = text;
        _ui.BufferPanel.Visibility = Visibility.Visible;
    }

    private void HideBuffer() => _ui.BufferPanel.Visibility = Visibility.Collapsed;

    // ------------------------------------------------------------ plugins

    private void OnPluginsChanged(Type t)
    {
        if (t == typeof(Core.Plugins.PluginRegistry.Button)) Dispatcher.BeginInvoke(AddPluginButtons);
    }

    private void AddPluginButtons()
    {
        if (_ui == null) return;
        _ui.PluginButtons.Children.Clear();
        foreach (var b in Core.Plugins.PluginRegistry.Of<Core.Plugins.PluginRegistry.Button>().Where(b => b.InPlayer))
        {
            var reg = b;
            var btn = new System.Windows.Controls.Button { Content = b.Icon, ToolTip = b.ToolTip, Style = (Style)_ui.FindResource("PBtn") };
            btn.Click += (_, _) => Core.Plugins.PluginManager.Guard(reg.Owner, "player button", () => reg.Click(btn), tellUser: true);
            _ui.PluginButtons.Children.Add(btn);
        }
    }

    internal bool PluginCommand(string[] args)
    {
        if (_mpv == null || _closing) return false;
        _mpv.Command(args);
        return true;
    }

    internal string? PluginGet(string name) => _mpv == null || _closing ? null : _mpv.Get(name);

    internal bool PluginSet(string name, string value)
    {
        if (_mpv == null || _closing) return false;
        _mpv.Set(name, value);
        return true;
    }

    internal void PluginPause(bool pause)
    {
        if (_mpv == null || _closing || _paused == pause) return;
        TogglePause();
    }

    internal void PluginOsd(string text) { if (_ui != null && !_closing) ShowOsd(text); }

    private void RaisePluginEvent(string kind, bool finished = false)
    {
        if (_entry == null) return;
        try { Core.Plugins.PluginPlayback.Raise(kind, Current, _pos, _dur, _paused && !_prebuffering, _entry.IsLive, _entry.IsLocal, finished); }
        catch (Exception ex) { Log.Warn("plugin playback event: " + ex.Message); }
    }

    private void ShowOsd(string text)
    {
        _ui.OsdText.Text = text;
        _ui.OsdText.Visibility = Visibility.Visible;
        _osdTimer?.Stop();
        _osdTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
        _osdTimer.Tick += (_, _) => { _ui.OsdText.Visibility = Visibility.Collapsed; _osdTimer?.Stop(); };
        _osdTimer.Start();
    }

    // ------------------------------------------------------------ taskbar

    private TaskbarItemInfo BuildTaskbar()
    {
        var info = new TaskbarItemInfo();
        ThumbButtonInfo B(string glyph, string desc, Action a)
        {
            var b = new ThumbButtonInfo { ImageSource = Glyph(glyph), Description = desc };
            b.Click += (_, _) => a();
            return b;
        }
        info.ThumbButtonInfos.Add(B("\uE892", Loc.T("Player.Prev"), PlayPrevious));
        info.ThumbButtonInfos.Add(B("\uE769", Loc.T("Player.Pause"), TogglePause));
        info.ThumbButtonInfos.Add(B("\uE893", Loc.T("Player.Next"), () => PlayNext(user: true)));
        return info;
    }

    private static ImageSource Glyph(string glyph)
    {
        var tb = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe Fluent Icons"), 24, Brushes.White, 1.0);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen()) dc.DrawText(tb, new Point((32 - tb.Width) / 2, (32 - tb.Height) / 2));
        var rtb = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    // ------------------------------------------------------------ reporting / offline recording

    private object ProgressBody(string? evt = null) => new
    {
        ItemId = Current.Id,
        MediaSourceId = _entry?.MediaSourceId,
        PlaySessionId = _entry?.PlaySessionId,
        LiveStreamId = _entry?.LiveStreamId,
        PositionTicks = (long)(_pos * TimeSpan.TicksPerSecond),
        IsPaused = _paused,
        IsMuted = _muted,
        VolumeLevel = (int)Math.Min(100, _volume),
        CanSeek = _entry?.IsLive != true,
        PlayMethod = _entry?.IsTranscode == true ? "Transcode" : "DirectPlay",
        EventName = evt,
        PlaybackStartTimeTicks = _sessionStartUtc.Ticks,
    };

    private async Task ReportStartAsync()
    {
        _sessionStartUtc = DateTime.UtcNow;
        _lastReport = DateTime.UtcNow;
        RaisePluginEvent("start");
        await UpdateDiscordAsync();
        if (!AppState.IsOnline || AppState.Api == null) return;
        try { await AppState.Api.ReportStartAsync(ProgressBody()); }
        catch (Exception ex) { Log.Warn("report start: " + ex.Message); }
    }

    private async Task ReportProgressAsync(string evt)
    {
        var posTicks = (long)(_pos * TimeSpan.TicksPerSecond);
        RaisePluginEvent("progress");
        if (_entry?.IsLocal == true) OfflineStore.RecordProgress(Current.Id, posTicks, false, dirty: !AppState.IsOnline);
        if (!AppState.IsOnline || AppState.Api == null) return;
        try { await AppState.Api.ReportProgressAsync(ProgressBody(evt)); }
        catch (Exception ex) { Log.Warn("report progress: " + ex.Message); }
    }

    /// <summary>Final report for the current item. Offline (or failed): stored locally and synced later.</summary>
    private async Task ReportStopAsync()
    {
        if (_stopped || _entry == null || !_fileLoaded) return;
        _stopped = true;
        var item = Current;
        var posTicks = (long)(_pos * TimeSpan.TicksPerSecond);
        if (_entry.IsLive)
        {
            RaisePluginEvent("stop");
            // live TV: only tell the server, so it closes the tuner; nothing to remember
            if (AppState.IsOnline && AppState.Api != null)
            {
                try { await AppState.Api.ReportStoppedAsync(new { ItemId = item.Id, MediaSourceId = _entry.MediaSourceId, PlaySessionId = _entry.PlaySessionId, LiveStreamId = _entry.LiveStreamId, PositionTicks = posTicks }); }
                catch (Exception ex) { Log.Warn("report stop (live): " + ex.Message); }
            }
            return;
        }
        var runtime = item.RunTimeTicks ?? (long)(_dur * TimeSpan.TicksPerSecond);
        var played = _eof || (runtime > 0 && posTicks >= runtime * 0.9);
        RaisePluginEvent("stop", played);
        var sent = false;
        if (AppState.IsOnline && AppState.Api != null)
        {
            try
            {
                await AppState.Api.ReportStoppedAsync(new
                {
                    ItemId = item.Id, MediaSourceId = _entry.MediaSourceId, PlaySessionId = _entry.PlaySessionId,
                    PositionTicks = played ? runtime : posTicks,
                });
                if (played) await AppState.Api.MarkPlayedAsync(item.Id);
                sent = true;
            }
            catch (Exception ex) { Log.Warn("report stop: " + ex.Message); }
        }
        // Local copy (offline library, and the sync queue when the server did not get it)
        if (!sent || OfflineStore.Get(item.Id) != null)
            OfflineStore.RecordProgress(item.Id, played ? 0 : posTicks, played, dirty: !sent);
        if (!sent && _watchedSec > 5)
        {
            OfflineStore.AddSession(new OfflineSession
            {
                ItemId = item.Id, StartedUtc = _sessionStartUtc, EndedUtc = DateTime.UtcNow,
                WatchedTicks = (long)(_watchedSec * TimeSpan.TicksPerSecond), PositionTicks = posTicks, Played = played,
            });
        }
        if (!sent) OfflineStore.Save();
        item.UserData ??= new UserItemData();
        item.UserData.PlaybackPositionTicks = played ? 0 : posTicks;
        item.UserData.Played = played || item.UserData.Played;
        if (played && AppState.IsOnline) _ = DownloadManager.AutoDownloadNextAsync();
    }

    private void OnPosterReady() => Dispatcher.BeginInvoke(() => { if (!_closing) _ = UpdateDiscordAsync(); });

    private async Task UpdateDiscordAsync()
    {
        try { await DiscordRpc.SetWatchingAsync(Current, _pos, _dur, _paused && !_prebuffering); }
        catch { }
    }

    // ------------------------------------------------------------ closing

    /// <summary>Stops playback, reports the position and gives the main window back.</summary>
    public void Close()
    {
        if (_closing) return;
        _closing = true;
        SyncPlay.ChatReceived -= OnSyncChat;
        SyncPlay.Notice -= OnSyncNotice;
        DiscordRpc.PosterReady -= OnPosterReady;
        Core.Plugins.PluginRegistry.Changed -= OnPluginsChanged;
        Log.Info($"Player closed at {_pos:0} s");
        _tick.Stop();
        _hide.Stop();
        _clickTimer.Stop();
        _osdTimer?.Stop();
        Power.KeepAwake(false);
        _ = ReportStopAsync();          // uses the last known position, not mpv
        _ = DiscordRpc.ClearAsync();
        MediaControls.Clear("video");
        try { _mpv?.Command("stop"); } catch { }
        _mpv?.Dispose();                // before the video surface goes away
        _mpv = null;
        try { _ui?.Close(); } catch { }
        _win.LocationChanged -= OnWindowMoved;
        _win.SizeChanged -= OnWindowMoved;
        _win.StateChanged -= OnWindowMoved;
        if (_fullscreen) _win.SetFullscreen(false);
        _win.HidePlayer(this);
        Closed?.Invoke();
        // refresh the page underneath (progress bars)
        Dispatcher.BeginInvoke(() => Nav.Frame?.Refresh(), DispatcherPriority.Background);
    }
}

internal static class OverlayExtensions
{
    public static bool IsMouseOverBottomBar(this ControlsOverlay ui) => ui.BottomBar.IsMouseOver || ui.TopBar.IsMouseOver;
}
