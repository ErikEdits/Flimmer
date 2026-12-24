using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Flimmer.Core;

namespace Flimmer.Views;

/// <summary>Live TV calls of the Jellyfin API.</summary>
public static class LiveTvApi
{
    private const string ProgramFields = "Overview,ChannelInfo,Genres";

    public static async Task<List<BaseItem>> ChannelsAsync(JellyfinApi api) =>
        (await api.GetAsync<ItemsResult>($"/LiveTv/Channels?userId={api.UserId}&addCurrentProgram=true&enableImageTypes=Primary&fields=PrimaryImageAspectRatio&limit=500")).Items;

    public static async Task<List<BaseItem>> ProgramsAsync(JellyfinApi api, DateTime fromUtc, DateTime toUtc, IEnumerable<string>? channelIds = null)
    {
        var ch = channelIds != null ? "&channelIds=" + string.Join(',', channelIds) : "";
        return (await api.GetAsync<ItemsResult>($"/LiveTv/Programs?userId={api.UserId}&minEndDate={Iso(fromUtc)}&maxStartDate={Iso(toUtc)}&sortBy=StartDate&enableImages=false&fields={ProgramFields}&limit=5000{ch}")).Items;
    }

    public static async Task<List<BaseItem>> RecordingsAsync(JellyfinApi api) =>
        (await api.GetAsync<ItemsResult>($"/LiveTv/Recordings?userId={api.UserId}&fields=Overview,PrimaryImageAspectRatio,MediaSources&enableImageTypes=Primary,Thumb,Backdrop")).Items;

    public static async Task<List<JsonObject>> TimersAsync(JellyfinApi api) =>
        (await api.GetAsync<JsonObject>("/LiveTv/Timers?isActive=false&isScheduled=true"))["Items"]?.AsArray().OfType<JsonObject>().ToList() ?? new();

    public static async Task<List<JsonObject>> SeriesTimersAsync(JellyfinApi api) =>
        (await api.GetAsync<JsonObject>("/LiveTv/SeriesTimers"))["Items"]?.AsArray().OfType<JsonObject>().ToList() ?? new();

    /// <summary>Schedules a recording of one program (series = all episodes) with the server's default settings.</summary>
    public static async Task RecordAsync(JellyfinApi api, string programId, bool series)
    {
        var defaults = await api.GetAsync<JsonObject>($"/LiveTv/Timers/Defaults?programId={programId}");
        await api.PostAsync(series ? "/LiveTv/SeriesTimers" : "/LiveTv/Timers", defaults);
    }

    public static Task CancelTimerAsync(JellyfinApi api, string timerId) => api.DeleteAsync($"/LiveTv/Timers/{timerId}");
    public static Task CancelSeriesTimerAsync(JellyfinApi api, string id) => api.DeleteAsync($"/LiveTv/SeriesTimers/{id}");

    private static string Iso(DateTime utc) => Uri.EscapeDataString(utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ"));
}

/// <summary>Live TV: channels with what is on, TV guide (EPG), recordings and scheduled recordings.</summary>
public sealed class LiveTvPage : Page
{
    private const double PxPerMin = 6, RowH = 62, ChanW = 190, HeadH = 34;
    private readonly BaseItem? _view;
    private readonly Grid _root = new();
    private readonly StackPanel _tabsPanel = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 6) };
    private readonly ContentControl _content = new();
    private readonly Grid _overlay = new() { Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)) };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(30) };
    private string _tab = "channels";
    private List<BaseItem> _channels = new();
    private DateTime _guideStart;

    public string Tab => _tab;
    public int ChannelCount => _channels.Count;
    public int ProgramCount { get; private set; }

    public LiveTvPage(BaseItem? view, string tab = "channels")
    {
        _view = view;
        _tab = tab;
        Foreground = MusicUi.B("Fg");
        var top = new StackPanel { Margin = new Thickness(70, 22, 28, 0) };
        top.Children.Add(new TextBlock { Text = view?.Name ?? Loc.T("Tv.Title"), Style = MusicUi.S("H1") });
        top.Children.Add(_tabsPanel);
        var dock = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        dock.Children.Add(_content);
        _root.Children.Add(dock);
        _root.Children.Add(_overlay);
        Content = _root;
        _overlay.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource == _overlay) HideOverlay(); };
        _tick.Tick += async (_, _) => { if (_tab == "channels") await ShowAsync(); else if (_tab == "guide") UpdateNowLine(); };
        Loaded += async (_, _) => { _tick.Start(); if (_content.Content == null) await ShowAsync(); };
        Unloaded += (_, _) => _tick.Stop();
    }

    private void BuildTabs()
    {
        _tabsPanel.Children.Clear();
        void Tab(string id, string text)
        {
            var b = new Button { Style = MusicUi.S("Ghost"), Content = text, Padding = new Thickness(16, 6, 16, 6), FontWeight = _tab == id ? FontWeights.SemiBold : FontWeights.Normal, Foreground = MusicUi.B(_tab == id ? "Fg" : "Fg2") };
            b.Click += async (_, _) => { _tab = id; await ShowAsync(); };
            _tabsPanel.Children.Add(b);
        }
        Tab("channels", Loc.T("Tv.Channels"));
        Tab("guide", Loc.T("Tv.Guide"));
        Tab("recordings", Loc.T("Tv.Recordings"));
        Tab("scheduled", Loc.T("Tv.Scheduled"));
    }

    public async Task ShowAsync()
    {
        BuildTabs();
        var api = AppState.Api;
        if (api == null || !AppState.IsOnline) { _content.Content = Pad(Note(Loc.T("Tv.OnlineOnly"))); return; }
        if (_content.Content == null) _content.Content = Pad(Note(Loc.T("Common.Loading")));
        try
        {
            switch (_tab)
            {
                case "guide": await ShowGuideAsync(api); break;
                case "recordings": await ShowRecordingsAsync(api); break;
                case "scheduled": await ShowScheduledAsync(api); break;
                default: await ShowChannelsAsync(api); break;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("live tv: " + ex.Message);
            _content.Content = Pad(Note(ex.Message));
        }
    }

    private static TextBlock Note(string t) => new() { Text = t, Style = MusicUi.S("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private static FrameworkElement Pad(UIElement e) => new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Border { Padding = new Thickness(70, 4, 28, 40), Child = e } };

    private static string Hm(DateTime? utc) => utc?.ToLocalTime().ToString("HH:mm") ?? "";

    private static double Fraction(BaseItem p)
    {
        if (p.StartDate is not DateTime s || p.EndDate is not DateTime e || e <= s) return 0;
        return Math.Clamp((DateTime.UtcNow - s.ToUniversalTime()).TotalSeconds / (e - s).TotalSeconds, 0, 1);
    }

    private static FrameworkElement Logo(BaseItem ch, double size)
    {
        var g = new Grid { Width = size * 1.6, Height = size };
        g.Children.Add(new TextBlock { Text = ch.ChannelNumber ?? ch.Number ?? "", FontSize = size * 0.42, FontWeight = FontWeights.SemiBold, Foreground = MusicUi.B("Fg2"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        if (ch.ImageTags.TryGetValue("Primary", out var tag) && AppState.Api != null)
        {
            var img = new Image { Stretch = Stretch.Uniform };
            Img.SetDecodeWidth(img, (int)(size * 3));
            Img.SetUrl(img, AppState.Api.ImageUrl(ch.Id, "Primary", tag, (int)(size * 2)));
            g.Children.Add(new Border { Background = MusicUi.B("Bg2"), Child = img });
        }
        return new Border { CornerRadius = new CornerRadius(6), Background = MusicUi.B("Bg2"), ClipToBounds = true, Child = g };
    }

    // ------------------------------------------------------------ channels

    private async Task ShowChannelsAsync(JellyfinApi api)
    {
        _channels = await LiveTvApi.ChannelsAsync(api);
        var now = DateTime.UtcNow;
        var next = (await LiveTvApi.ProgramsAsync(api, now, now.AddHours(3))).Where(p => p.StartDate > now).GroupBy(p => p.ChannelId ?? "").ToDictionary(g => g.Key, g => g.First());
        var list = new StackPanel();
        if (_channels.Count == 0) list.Children.Add(Note(Loc.T("Tv.NoChannels")));
        foreach (var ch in _channels)
        {
            var row = new Grid { Margin = new Thickness(6, 0, 6, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
            var logo = Logo(ch, 44);
            logo.HorizontalAlignment = HorizontalAlignment.Left;
            row.Children.Add(logo);
            var name = new TextBlock { Text = ch.Name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            var nowSp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) };
            if (ch.CurrentProgram is { } cp)
            {
                nowSp.Children.Add(new TextBlock { Text = cp.Name, TextTrimming = TextTrimming.CharacterEllipsis });
                nowSp.Children.Add(new TextBlock { Text = $"{Hm(cp.StartDate)} – {Hm(cp.EndDate)}", Style = MusicUi.S("Small") });
                nowSp.Children.Add(new ProgressBar { Value = Fraction(cp) * 100, Height = 3, Margin = new Thickness(0, 5, 0, 0), MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left, Width = 360 });
            }
            else nowSp.Children.Add(new TextBlock { Text = Loc.T("Tv.NoInfo"), Foreground = MusicUi.B("Fg3") });
            Grid.SetColumn(nowSp, 2);
            row.Children.Add(nowSp);
            if (next.TryGetValue(ch.Id, out var np))
            {
                var nx = new TextBlock { Text = $"{Loc.T("Tv.Next")} {Hm(np.StartDate)}  {np.Name}", Foreground = MusicUi.B("Fg2"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetColumn(nx, 3);
                row.Children.Add(nx);
            }
            var b = new Button { Style = MusicUi.S("Ghost"), Content = row, Tag = ch, Padding = new Thickness(0, 8, 0, 8), HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = Loc.T("Tv.Watch") };
            var channel = ch;
            b.Click += (_, _) => Nav.Play(channel);
            list.Children.Add(b);
        }
        _content.Content = Pad(list);
    }

    // ------------------------------------------------------------ guide

    private Canvas? _guideCanvas;
    private Rectangle? _nowLine;
    private ScrollViewer? _guideScroll;

    private async Task ShowGuideAsync(JellyfinApi api)
    {
        if (_channels.Count == 0) _channels = await LiveTvApi.ChannelsAsync(api);
        var now = DateTime.UtcNow;
        _guideStart = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute >= 30 ? 30 : 0, 0, DateTimeKind.Utc).AddMinutes(-30);
        var end = _guideStart.AddHours(24);
        var programs = await LiveTvApi.ProgramsAsync(api, _guideStart, end);
        ProgramCount = programs.Count;
        var byChannel = programs.GroupBy(p => p.ChannelId ?? "").ToDictionary(g => g.Key, g => g.ToList());
        var width = (end - _guideStart).TotalMinutes * PxPerMin;
        var height = _channels.Count * RowH;

        var grid = new Grid { Margin = new Thickness(70, 4, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ChanW) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeadH) });
        grid.RowDefinitions.Add(new RowDefinition());

        // time header
        var head = new Canvas { Width = width, Height = HeadH, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        for (var t = _guideStart; t < end; t = t.AddMinutes(30))
        {
            var x = (t - _guideStart).TotalMinutes * PxPerMin;
            var lbl = new TextBlock { Text = t.ToLocalTime().ToString(t.ToLocalTime().TimeOfDay == TimeSpan.Zero ? "ddd HH:mm" : "HH:mm", Loc.Culture), Foreground = MusicUi.B("Fg2"), FontSize = 12 };
            Canvas.SetLeft(lbl, x + 6);
            Canvas.SetTop(lbl, 8);
            head.Children.Add(lbl);
            var tick = new Rectangle { Width = 1, Height = 10, Fill = MusicUi.B("Fg3") };
            Canvas.SetLeft(tick, x);
            Canvas.SetTop(tick, HeadH - 10);
            head.Children.Add(tick);
        }
        var headScroll = new ScrollViewer { Content = head, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetColumn(headScroll, 1);
        grid.Children.Add(headScroll);

        // channel column
        var chans = new StackPanel();
        foreach (var ch in _channels)
        {
            var sp = new DockPanel { Margin = new Thickness(0, 0, 8, 0) };
            var logo = Logo(ch, 34);
            logo.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(logo, Dock.Left);
            sp.Children.Add(logo);
            sp.Children.Add(new TextBlock { Text = ch.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var b = new Button { Style = MusicUi.S("Ghost"), Content = sp, Height = RowH, Margin = new Thickness(0), Padding = new Thickness(4, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = Loc.T("Tv.Watch") };
            var channel = ch;
            b.Click += (_, _) => Nav.Play(channel);
            chans.Children.Add(b);
        }
        var chanScroll = new ScrollViewer { Content = chans, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
        Grid.SetRow(chanScroll, 1);
        grid.Children.Add(chanScroll);

        // programs
        var canvas = new Canvas { Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        for (var r = 0; r < _channels.Count; r++)
        {
            var line = new Rectangle { Width = width, Height = 1, Fill = MusicUi.B("Bg2") };
            Canvas.SetTop(line, (r + 1) * RowH - 1);
            canvas.Children.Add(line);
            if (!byChannel.TryGetValue(_channels[r].Id, out var list)) continue;
            foreach (var p in list)
            {
                if (p.StartDate is not DateTime ps || p.EndDate is not DateTime pe) continue;
                var x1 = Math.Max(0, (ps.ToUniversalTime() - _guideStart).TotalMinutes * PxPerMin);
                var x2 = Math.Min(width, (pe.ToUniversalTime() - _guideStart).TotalMinutes * PxPerMin);
                if (x2 - x1 < 4) continue;
                var airing = ps.ToUniversalTime() <= now && pe.ToUniversalTime() > now;
                var sp = new StackPanel { Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                var title = new StackPanel { Orientation = Orientation.Horizontal };
                if (p.TimerId != null || p.SeriesTimerId != null) title.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Brushes.IndianRed, Margin = new Thickness(0, 0, 6, 0), ToolTip = Loc.T("Tv.WillRecord") });
                title.Children.Add(new TextBlock { Text = p.Name, FontWeight = airing ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis });
                sp.Children.Add(title);
                sp.Children.Add(new TextBlock { Text = $"{Hm(p.StartDate)} – {Hm(p.EndDate)}", Style = MusicUi.S("Small"), TextTrimming = TextTrimming.CharacterEllipsis });
                var cell = new Button
                {
                    Style = MusicUi.S("Ghost"), Width = x2 - x1 - 3, Height = RowH - 5, Padding = new Thickness(0), Content = sp, ToolTip = p.Name,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = airing ? new SolidColorBrush(Color.FromArgb(0x33, 0xA6, 0x5C, 0xFF)) : (Brush)MusicUi.B("Bg1"),
                };
                var program = p;
                var channel = _channels[r];
                cell.Click += (_, _) => ShowProgram(program, channel);
                Canvas.SetLeft(cell, x1 + 1);
                Canvas.SetTop(cell, r * RowH + 2);
                canvas.Children.Add(cell);
            }
        }
        _nowLine = new Rectangle { Width = 2, Height = height, Fill = Brushes.IndianRed, IsHitTestVisible = false };
        canvas.Children.Add(_nowLine);
        _guideCanvas = canvas;
        UpdateNowLine();
        var body = new ScrollViewer { Content = canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        body.ScrollChanged += (_, _) =>
        {
            headScroll.ScrollToHorizontalOffset(body.HorizontalOffset);
            chanScroll.ScrollToVerticalOffset(body.VerticalOffset);
        };
        chanScroll.PreviewMouseWheel += (_, e) => { body.ScrollToVerticalOffset(body.VerticalOffset - e.Delta); e.Handled = true; };
        Grid.SetRow(body, 1);
        Grid.SetColumn(body, 1);
        grid.Children.Add(body);
        _guideScroll = body;
        _content.Content = grid;
        body.Loaded += (_, _) => body.ScrollToHorizontalOffset(Math.Max(0, (DateTime.UtcNow - _guideStart).TotalMinutes * PxPerMin - 120));
    }

    private void UpdateNowLine()
    {
        if (_nowLine == null) return;
        Canvas.SetLeft(_nowLine, (DateTime.UtcNow - _guideStart).TotalMinutes * PxPerMin);
    }

    // ------------------------------------------------------------ program card (overlay, no extra window)

    public void ShowProgram(BaseItem p, BaseItem? channel)
    {
        var card = new Border { Background = MusicUi.B("Bg1"), CornerRadius = new CornerRadius(12), Padding = new Thickness(26), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = p.Name, Style = MusicUi.S("H2"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
        var meta = new List<string> { $"{p.StartDate?.ToLocalTime().ToString("ddd, d. MMM HH:mm", Loc.Culture)} – {Hm(p.EndDate)}" };
        if (channel != null) meta.Add(channel.Name);
        if (!string.IsNullOrEmpty(p.EpisodeTitle)) meta.Add(p.EpisodeTitle!);
        if (p.Genres.Count > 0) meta.Add(string.Join(", ", p.Genres));
        sp.Children.Add(new TextBlock { Text = string.Join(" · ", meta), Foreground = MusicUi.B("Fg2"), TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(p.Overview)) sp.Children.Add(new TextBlock { Text = p.Overview, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0), Foreground = MusicUi.B("Fg2") });
        var buttons = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
        var now = DateTime.UtcNow;
        var airing = p.StartDate?.ToUniversalTime() <= now && p.EndDate?.ToUniversalTime() > now;
        if (airing && channel != null) buttons.Children.Add(MusicUi.TextButton(Loc.T("Tv.Watch"), () => { HideOverlay(); Nav.Play(channel); }, primary: true, glyph: "\uE768"));
        var api = AppState.Api!;
        async Task Do(Func<Task> a, string ok)
        {
            try
            {
                await a();
                HideOverlay();
                App.Tray?.Notify(ok, p.Name);
                await ShowAsync();
            }
            catch (Exception ex)
            {
                Log.Warn("record: " + ex.Message);
                sp.Children.Add(Note(ex.Message));
            }
        }
        if (p.EndDate?.ToUniversalTime() > now && AppState.CanRecord)
        {
            if (p.TimerId != null) buttons.Children.Add(MusicUi.TextButton(Loc.T("Tv.CancelRecord"), () => _ = Do(() => LiveTvApi.CancelTimerAsync(api, p.TimerId), Loc.T("Tv.Cancelled")), glyph: "\uE711"));
            else buttons.Children.Add(MusicUi.TextButton(Loc.T("Tv.Record"), () => _ = Do(() => LiveTvApi.RecordAsync(api, p.Id, false), Loc.T("Tv.Scheduled1")), glyph: "\uE7C8"));
            if (p.SeriesTimerId != null) buttons.Children.Add(MusicUi.TextButton(Loc.T("Tv.CancelSeries"), () => _ = Do(() => LiveTvApi.CancelSeriesTimerAsync(api, p.SeriesTimerId), Loc.T("Tv.Cancelled")), glyph: "\uE711"));
            else if (p.IsSeriesProgram == true) buttons.Children.Add(MusicUi.TextButton(Loc.T("Tv.RecordSeries"), () => _ = Do(() => LiveTvApi.RecordAsync(api, p.Id, true), Loc.T("Tv.Scheduled1")), glyph: "\uE8F1"));
        }
        buttons.Children.Add(MusicUi.TextButton(Loc.T("Common.Close"), HideOverlay));
        sp.Children.Add(buttons);
        card.Child = sp;
        _overlay.Children.Clear();
        _overlay.Children.Add(card);
        _overlay.Visibility = Visibility.Visible;
    }

    private void HideOverlay()
    {
        _overlay.Visibility = Visibility.Collapsed;
        _overlay.Children.Clear();
    }

    /// <summary>For tests: opens the card of the first program in the guide that starts later.</summary>
    public async Task<BaseItem?> OpenFirstUpcomingAsync()
    {
        var api = AppState.Api;
        if (api == null) return null;
        var now = DateTime.UtcNow;
        var p = (await LiveTvApi.ProgramsAsync(api, now, now.AddHours(6))).FirstOrDefault(x => x.StartDate > now);
        if (p != null) ShowProgram(p, _channels.FirstOrDefault(c => c.Id == p.ChannelId));
        return p;
    }

    // ------------------------------------------------------------ recordings and timers

    private async Task ShowRecordingsAsync(JellyfinApi api)
    {
        var recs = (await LiveTvApi.RecordingsAsync(api)).Select(Items.Decorate).ToList();
        var sp = new StackPanel();
        if (recs.Count == 0) { sp.Children.Add(Note(Loc.T("Tv.NoRecordings"))); _content.Content = Pad(sp); return; }
        var wrap = new WrapPanel { Margin = new Thickness(-8, 0, 0, 0) };
        foreach (var r in recs)
        {
            var img = new Image { Stretch = Stretch.UniformToFill, Width = 260, Height = 146 };
            Img.SetDecodeWidth(img, 390);
            Img.SetUrl(img, r.ThumbUrl ?? r.BackdropUrl ?? r.PosterUrl);
            var stack = new StackPanel { Width = 260 };
            stack.Children.Add(new Border { Width = 260, Height = 146, CornerRadius = new CornerRadius(8), Background = MusicUi.B("Bg2"), ClipToBounds = true, Child = new Grid { Children = { MusicUi.Glyph("\uE7C8", 36, MusicUi.B("Fg3")), img } } });
            stack.Children.Add(new TextBlock { Text = r.Name, Margin = new Thickness(2, 8, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            stack.Children.Add(new TextBlock { Text = string.Join(" · ", new[] { r.ChannelName, r.StartDate?.ToLocalTime().ToString("g", Loc.Culture) ?? r.DateCreated?.ToLocalTime().ToString("g", Loc.Culture), r.RuntimeText }.Where(x => !string.IsNullOrEmpty(x))), Style = MusicUi.S("Small"), Margin = new Thickness(2, 1, 2, 0) });
            if (r.ProgressPercent > 0) stack.Children.Add(new ProgressBar { Value = r.ProgressPercent, Height = 3, Margin = new Thickness(2, 4, 2, 0) });
            var b = new Button { Style = MusicUi.S("Ghost"), Padding = new Thickness(0), Margin = new Thickness(8), Content = stack, Tag = r };
            var rec = r;
            b.Click += (_, _) => Nav.Play(rec);
            wrap.Children.Add(b);
        }
        sp.Children.Add(wrap);
        ItemContextMenu.Attach(sp);
        _content.Content = Pad(sp);
    }

    private async Task ShowScheduledAsync(JellyfinApi api)
    {
        var timers = await LiveTvApi.TimersAsync(api);
        var series = await LiveTvApi.SeriesTimersAsync(api);
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = Loc.T("Tv.Upcoming"), Style = MusicUi.S("H2"), Margin = new Thickness(0, 6, 0, 8) });
        if (timers.Count == 0) sp.Children.Add(Note(Loc.T("Tv.NoTimers")));
        foreach (var t in timers.OrderBy(t => (string?)t["StartDate"]))
        {
            var start = DateTime.TryParse((string?)t["StartDate"], null, System.Globalization.DateTimeStyles.RoundtripKind, out var s) ? s : (DateTime?)null;
            var end = DateTime.TryParse((string?)t["EndDate"], null, System.Globalization.DateTimeStyles.RoundtripKind, out var e) ? e : (DateTime?)null;
            var id = (string?)t["Id"] ?? "";
            sp.Children.Add(TimerRow((string?)t["Name"] ?? "?", $"{start?.ToLocalTime().ToString("ddd, d. MMM HH:mm", Loc.Culture)} – {Hm(end)} · {(string?)t["ChannelName"]}",
                () => LiveTvApi.CancelTimerAsync(api, id)));
        }
        sp.Children.Add(new TextBlock { Text = Loc.T("Tv.SeriesTimers"), Style = MusicUi.S("H2"), Margin = new Thickness(0, 22, 0, 8) });
        if (series.Count == 0) sp.Children.Add(Note(Loc.T("Tv.NoSeriesTimers")));
        foreach (var t in series)
        {
            var id = (string?)t["Id"] ?? "";
            var any = (bool?)t["RecordAnyChannel"] == true;
            sp.Children.Add(TimerRow((string?)t["Name"] ?? "?", any ? Loc.T("Tv.AnyChannel") : (string?)t["ChannelName"] ?? "", () => LiveTvApi.CancelSeriesTimerAsync(api, id)));
        }
        _content.Content = Pad(sp);
    }

    private FrameworkElement TimerRow(string name, string sub, Func<Task> cancel)
    {
        var d = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var btn = !AppState.CanRecord ? new Button { Visibility = Visibility.Collapsed } : MusicUi.TextButton(Loc.T("Tv.CancelRecord"), async () =>
        {
            try { await cancel(); await ShowAsync(); }
            catch (Exception ex) { Log.Warn("cancel timer: " + ex.Message); }
        }, glyph: "\uE711");
        DockPanel.SetDock(btn, Dock.Right);
        d.Children.Add(btn);
        var dot = new Ellipse { Width = 10, Height = 10, Fill = Brushes.IndianRed, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(dot, Dock.Left);
        d.Children.Add(dot);
        var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        t.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold });
        t.Children.Add(new TextBlock { Text = sub, Style = MusicUi.S("Small") });
        d.Children.Add(t);
        return new Border { Background = MusicUi.B("Bg1"), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10, 10, 10), Margin = new Thickness(0, 0, 0, 6), Child = d };
    }
}
