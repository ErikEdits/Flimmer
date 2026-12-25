using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Flimmer.Core;

namespace Flimmer.Views;

/// <summary>Shared look for simple code-built pages.</summary>
public abstract class SimplePage : Page
{
    protected readonly StackPanel Body = new() { Margin = new Thickness(40, 22, 28, 40) };

    protected SimplePage(string title)
    {
        Foreground = B("Fg");
        Body.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.FindResource("H1") });
        Content = new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    protected static Brush B(string key) => (Brush)Application.Current.FindResource(key);

    protected TextBlock H2(string text)
    {
        var t = new TextBlock { Text = text, Style = (Style)Application.Current.FindResource("H2") };
        Body.Children.Add(t);
        return t;
    }

    protected TextBlock Muted(string text, Panel? into = null)
    {
        var t = new TextBlock { Text = text, Style = (Style)Application.Current.FindResource("Muted"), Margin = new Thickness(0, 4, 0, 4) };
        (into ?? Body).Children.Add(t);
        return t;
    }

    protected Border Card(UIElement child, Panel? into = null)
    {
        var b = new Border { Background = B("Bg1"), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 10, 8), Child = child };
        (into ?? Body).Children.Add(b);
        return b;
    }
}

/// <summary>Upcoming episodes of the user's series (Flimmer Companion plugin, data from TMDb).</summary>
public sealed class CalendarPage : SimplePage
{
    public CalendarPage() : base(Loc.T("Nav.Calendar"))
    {
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        while (Body.Children.Count > 1) Body.Children.RemoveAt(1);
        if (!AppState.HasPlugin("calendar") || AppState.Api == null)
        {
            Muted(Loc.T("Plugin.Missing"));
            return;
        }
        List<FlimmerCalendarEntry> list;
        try { list = await AppState.Api.GetCalendarAsync(DateTime.Today.AddDays(-7), DateTime.Today.AddDays(45)); }
        catch (Exception ex) { Muted(ex.Message); return; }
        if (list.Count == 0) { Muted(Loc.T("Calendar.Empty")); return; }
        foreach (var day in list.Where(e => e.AirDate != null).GroupBy(e => e.AirDate!.Value.Date).OrderBy(g => g.Key))
        {
            var label = day.Key == DateTime.Today ? Loc.T("Calendar.Today")
                : day.Key == DateTime.Today.AddDays(1) ? Loc.T("Calendar.Tomorrow")
                : day.Key == DateTime.Today.AddDays(-1) ? Loc.T("Calendar.Yesterday")
                : day.Key.ToString("dddd, d. MMMM", Loc.Culture);
            var h = H2(label);
            if (day.Key < DateTime.Today) h.Foreground = B("Fg3");
            var wrap = new WrapPanel();
            Body.Children.Add(wrap);
            foreach (var e in day)
            {
                var row = new DockPanel { Width = 420 };
                var img = new Image { Width = 60, Height = 90, Stretch = Stretch.UniformToFill };
                Img.SetUrl(img, e.PosterUrl);
                row.Children.Add(new Border { Child = img, CornerRadius = new CornerRadius(4), ClipToBounds = true, Background = B("Bg2"), Margin = new Thickness(0, 0, 12, 0) });
                var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(new TextBlock { Text = e.SeriesName, FontWeight = FontWeights.SemiBold, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis });
                sp.Children.Add(new TextBlock { Text = $"S{e.SeasonNumber}:E{e.EpisodeNumber} · {e.EpisodeName}", Foreground = B("Fg2"), TextTrimming = TextTrimming.CharacterEllipsis });
                sp.Children.Add(new TextBlock
                {
                    Text = e.InLibrary ? Loc.T("Calendar.InLibrary") : day.Key <= DateTime.Today ? Loc.T("Calendar.Missing") : Loc.T("Calendar.Upcoming"),
                    Foreground = e.InLibrary ? B("Success") : B("Fg3"), FontSize = 12, Margin = new Thickness(0, 4, 0, 0),
                });
                row.Children.Add(sp);
                var card = Card(row, wrap);
                if (e.InLibrary && e.EpisodeId != null)
                {
                    card.Cursor = System.Windows.Input.Cursors.Hand;
                    var id = e.EpisodeId;
                    card.MouseLeftButtonUp += (_, _) => Nav.Go(new DetailsPage(new BaseItem { Id = id, Type = "Episode", Name = e.EpisodeName ?? "" }));
                }
                else if (e.SeriesId != null)
                {
                    card.Cursor = System.Windows.Input.Cursors.Hand;
                    var sid = e.SeriesId;
                    card.MouseLeftButtonUp += (_, _) => Nav.Go(new DetailsPage(new BaseItem { Id = sid, Type = "Series", Name = e.SeriesName }));
                }
            }
        }
    }
}

/// <summary>Watch statistics (Flimmer Companion plugin).</summary>
public sealed class StatsPage : SimplePage
{
    public StatsPage() : base(Loc.T("Nav.Stats"))
    {
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        while (Body.Children.Count > 1) Body.Children.RemoveAt(1);
        if (!AppState.HasPlugin("stats") || AppState.Api == null) { Muted(Loc.T("Plugin.Missing")); return; }
        FlimmerStats s;
        try { s = await AppState.Api.GetStatsAsync(); }
        catch (Exception ex) { Muted(ex.Message); return; }

        var tiles = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        Body.Children.Add(tiles);
        void Tile(string label, string value)
        {
            var sp = new StackPanel { MinWidth = 150 };
            sp.Children.Add(new TextBlock { Text = label, Foreground = B("Fg3"), FontSize = 12 });
            sp.Children.Add(new TextBlock { Text = value, FontSize = 26, FontWeight = FontWeights.SemiBold });
            Card(sp, tiles);
        }
        Tile(Loc.T("Stats.Hours"), Dur(s.TotalHours));
        Tile(Loc.T("Common.Movies"), s.MoviesWatched.ToString());
        Tile(Loc.T("Common.Episodes"), s.EpisodesWatched.ToString());
        Tile(Loc.T("Stats.Offline"), Dur(s.OfflineHours));

        Bars(Loc.T("Stats.ByGenre"), s.ByGenre.OrderByDescending(g => g.Hours).Take(10).Select(g => (g.Name, g.Hours)).ToList());
        Bars(Loc.T("Stats.TopSeries"), s.TopSeries.Take(10).Select(g => (g.Name, g.Hours)).ToList());
        Bars(Loc.T("Stats.ByMonth"), s.ByMonth.OrderBy(m => m.Month).TakeLast(12).Select(m => (m.Month, m.Hours)).ToList());
    }

    private static string Dur(double hours) => hours < 1 ? $"{Math.Round(hours * 60)} Min." : $"{hours:0.#} h";

    private void Bars(string title, List<(string name, double hours)> rows)
    {
        if (rows.Count == 0) return;
        H2(title);
        var max = Math.Max(0.01, rows.Max(r => r.hours));
        foreach (var (name, hours) in rows)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(480) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = name, Foreground = B("Fg2"), TextTrimming = TextTrimming.CharacterEllipsis });
            var bar = new Border { Background = B("Accent"), CornerRadius = new CornerRadius(3), Height = 12, Width = 480 * hours / max, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(bar, 1);
            g.Children.Add(bar);
            var t = new TextBlock { Text = Dur(hours), Margin = new Thickness(10, 0, 0, 0), Foreground = B("Fg3") };
            Grid.SetColumn(t, 2);
            g.Children.Add(t);
            Body.Children.Add(g);
        }
    }
}

/// <summary>Server administration: who is watching, library scan, link to the web dashboard.</summary>
public sealed class AdminPage : SimplePage
{
    private readonly StackPanel _sessions = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };

    public AdminPage() : base(Loc.T("Nav.Admin"))
    {
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var scan = new Button { Content = Loc.T("Admin.Scan"), Margin = new Thickness(0, 0, 8, 0) };
        scan.Click += async (_, _) =>
        {
            try { await AppState.Api!.RefreshLibraryAsync(); Dialogs.Info(Loc.T("Admin.ScanStarted")); }
            catch (Exception ex) { Dialogs.Error(ex.Message); }
        };
        var dash = new Button { Content = Loc.T("Admin.Dashboard"), Margin = new Thickness(0, 0, 8, 0) };
        dash.Click += (_, _) => Process.Start(new ProcessStartInfo($"{AppState.Api!.BaseUrl}/web/#/dashboard") { UseShellExecute = true });
        var users = new Button { Content = Loc.T("Admin.Users") };
        users.Click += (_, _) => Process.Start(new ProcessStartInfo($"{AppState.Api!.BaseUrl}/web/#/dashboard/users") { UseShellExecute = true });
        actions.Children.Add(scan);
        actions.Children.Add(dash);
        actions.Children.Add(users);
        Body.Children.Add(actions);
        H2(Loc.T("Admin.Now"));
        Body.Children.Add(_sessions);
        _timer.Tick += async (_, _) => await LoadAsync();
        Loaded += async (_, _) => { await LoadAsync(); _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    private async Task LoadAsync()
    {
        if (AppState.Api == null || !AppState.IsOnline) return;
        List<SessionInfo> list;
        try { list = await AppState.Api.GetSessionsAsync(); }
        catch (Exception ex) { _sessions.Children.Clear(); Muted(ex.Message, _sessions); return; }
        _sessions.Children.Clear();
        var active = list.Where(s => s.UserName != null).OrderByDescending(s => s.NowPlayingItem != null).ToList();
        if (active.Count == 0) Muted(Loc.T("Admin.NoSessions"), _sessions);
        foreach (var s in active)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = $"{s.UserName}  ·  {s.Client} ({s.DeviceName})", FontWeight = FontWeights.SemiBold });
            if (s.NowPlayingItem is { } np)
            {
                var title = np.Type == "Episode" ? $"{np.SeriesName} S{np.ParentIndexNumber}:E{np.IndexNumber} · {np.Name}" : np.Name;
                var pos = s.PlayState?.PositionTicks is long p ? TimeSpan.FromTicks(p).ToString(@"h\:mm\:ss") : "";
                var total = np.RunTimeTicks is long r ? TimeSpan.FromTicks(r).ToString(@"h\:mm\:ss") : "";
                sp.Children.Add(new TextBlock { Text = $"{(s.PlayState?.IsPaused == true ? "⏸" : "▶")} {title}  {pos} / {total}", Foreground = B("Accent") });
            }
            else
            {
                sp.Children.Add(new TextBlock { Text = string.Format(Loc.T("Admin.LastActive"), s.LastActivityDate?.ToLocalTime().ToString("t")), Foreground = B("Fg3"), FontSize = 12 });
            }
            Card(sp, _sessions);
        }
    }
}

/// <summary>Polls for newly added episodes of series the user watches and shows a Windows notification.</summary>
public static class NewEpisodeWatcher
{
    private static DispatcherTimer? _timer;
    private static DateTime _since = DateTime.UtcNow;

    public static void Start()
    {
        if (_timer != null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
        _timer.Tick += async (_, _) => await CheckAsync();
        _timer.Start();
    }

    private static async Task CheckAsync()
    {
        if (!AppState.Prefs.NotifyNewEpisodes || !AppState.IsOnline || AppState.Api == null) return;
        try
        {
            var res = await AppState.Api.GetItemsAsync($"recursive=true&includeItemTypes=Episode&sortBy=DateCreated&sortOrder=Descending&limit=20&fields=DateCreated&minDateLastSaved={_since:yyyy-MM-ddTHH:mm:ssZ}");
            var fresh = res.Items.Where(i => i.DateCreated?.ToUniversalTime() > _since).ToList();
            _since = DateTime.UtcNow;
            if (fresh.Count == 0) return;
            // only series the user has started
            var nextUp = await AppState.Api.GetNextUpAsync(100);
            var watched = nextUp.Select(n => n.SeriesId).ToHashSet();
            var relevant = fresh.Where(f => watched.Contains(f.SeriesId)).ToList();
            if (relevant.Count == 0) return;
            var text = relevant.Count == 1
                ? $"{relevant[0].SeriesName} S{relevant[0].ParentIndexNumber}:E{relevant[0].IndexNumber} · {relevant[0].Name}"
                : string.Join(", ", relevant.Select(r => r.SeriesName).Distinct().Take(3)) + (relevant.Count > 3 ? " …" : "");
            App.Tray?.Notify(Loc.T("Notify.NewEpisodes"), text);
            _ = DownloadManager.AutoDownloadNextAsync();
        }
        catch (Exception ex) { Log.Warn("new episodes: " + ex.Message); }
    }
}
