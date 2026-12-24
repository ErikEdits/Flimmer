using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Flimmer.Core;
using Flimmer.Player;

namespace Flimmer.Views;

/// <summary>Podcasts: subscriptions, newest episodes, adding by search or RSS address.</summary>
public sealed class PodcastsPage : MusicPage
{
    private readonly TextBox _box = new() { MinWidth = 420, Padding = new Thickness(10, 7, 10, 7), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly StackPanel _results = new();
    private readonly StackPanel _subs = new();
    private readonly StackPanel _latest = new();
    private readonly TextBlock _status = new() { Style = MusicUi.S("Muted"), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };

    public PodcastsPage()
    {
        var head = new DockPanel();
        var refresh = MusicUi.TextButton(Loc.T("Pod.Refresh"), async () => { await Podcasts.CheckNewAsync(force: true, notify: (t, x) => App.Tray?.Notify(t, x)); await BuildAsync(); }, glyph: "\uE72C");
        DockPanel.SetDock(refresh, Dock.Right);
        head.Children.Add(refresh);
        head.Children.Add(H1(Loc.T("Pod.Title")));
        Body.Children.Add(head);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        row.Children.Add(_box);
        row.Children.Add(MusicUi.TextButton(Loc.T("Pod.SearchOrAdd"), () => _ = SearchOrAddAsync(), primary: true, glyph: "\uE721"));
        _box.KeyDown += (_, e) => { if (e.Key == Key.Enter) _ = SearchOrAddAsync(); };
        Body.Children.Add(row);
        Body.Children.Add(Muted(Loc.T("Pod.SearchHint")));
        Body.Children.Add(_status);
        Body.Children.Add(_results);
        Body.Children.Add(_subs);
        Body.Children.Add(_latest);
        Loaded += async (_, _) => { Podcasts.Changed += OnChanged; await BuildAsync(); };
        Unloaded += (_, _) => Podcasts.Changed -= OnChanged;
    }

    private void OnChanged() => Dispatcher.BeginInvoke(() => _ = BuildAsync(refresh: false));

    private bool _building;

    private async Task BuildAsync(bool refresh = false)
    {
        if (_building) return;
        _building = true;
        try
        {
            _subs.Children.Clear();
            _subs.Children.Add(H2(Loc.T("Pod.Subscriptions")));
            if (Podcasts.Subscriptions.Count == 0) _subs.Children.Add(Muted(Loc.T("Pod.None")));
            var wrap = new WrapPanel { Margin = new Thickness(-8, 0, 0, 0) };
            foreach (var s in Podcasts.Subscriptions.OrderBy(s => s.Title))
                wrap.Children.Add(Card(s.Title, s.Author, s.ImageUrl, () => Nav.Go(new PodcastPage(s.FeedUrl))));
            _subs.Children.Add(wrap);

            // newest episodes of all subscriptions (from the saved copies, refreshed on demand)
            _latest.Children.Clear();
            if (Podcasts.Subscriptions.Count == 0) return;
            _latest.Children.Add(H2(Loc.T("Pod.Latest")));
            var all = new List<(PodcastFeed feed, PodcastEpisode ep)>();
            foreach (var s in Podcasts.Subscriptions.ToList())
            {
                try
                {
                    var f = await Podcasts.GetFeedAsync(s.FeedUrl, refresh);
                    all.AddRange(f.Episodes.Take(10).Select(e => (f, e)));
                }
                catch (Exception ex) { Log.Warn("podcast feed: " + ex.Message); }
            }
            foreach (var (f, e) in all.OrderByDescending(x => x.ep.Published ?? DateTime.MinValue).Take(15))
                _latest.Children.Add(PodcastPage.EpisodeRow(f, e, f.Episodes, showShow: true));
        }
        finally { _building = false; }
    }

    private async Task SearchOrAddAsync()
    {
        var text = _box.Text.Trim();
        if (text.Length == 0) return;
        _results.Children.Clear();
        _status.Text = Loc.T("Common.Loading");
        try
        {
            if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                var feed = await Podcasts.SubscribeAsync(text);
                _status.Text = string.Format(Loc.T("Pod.Added"), feed.Title);
                _box.Text = "";
                return;
            }
            var hits = await Podcasts.SearchAsync(text);
            _status.Text = hits.Count == 0 ? Loc.T("Pod.NoHits") : "";
            if (hits.Count == 0) return;
            _results.Children.Add(H2(Loc.T("Pod.Results")));
            var wrap = new WrapPanel { Margin = new Thickness(-8, 0, 0, 0) };
            foreach (var h in hits)
            {
                var hit = h;
                wrap.Children.Add(Card(h.Title, h.Author, h.ImageUrl, () => Nav.Go(new PodcastPage(hit.FeedUrl, hit))));
            }
            _results.Children.Add(wrap);
        }
        catch (Exception ex)
        {
            Log.Warn("podcast search: " + ex.Message);
            _status.Text = ex is ArgumentException ? ex.Message : string.Format(Loc.T("Pod.Error"), ex.Message);
        }
    }

    public static Button Card(string title, string? author, string? image, Action open)
    {
        const double size = 168;
        var img = new Image { Stretch = Stretch.UniformToFill, Width = size, Height = size };
        Img.SetDecodeWidth(img, 252);
        Img.SetUrl(img, image);
        var stack = new StackPanel { Width = size };
        stack.Children.Add(new Border { Width = size, Height = size, CornerRadius = new CornerRadius(8), Background = MusicUi.B("Bg2"), ClipToBounds = true, Child = new Grid { Children = { MusicUi.Glyph("\uE720", 46, MusicUi.B("Fg3")), img } } });
        stack.Children.Add(new TextBlock { Text = title, Margin = new Thickness(2, 8, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13 });
        if (!string.IsNullOrEmpty(author)) stack.Children.Add(new TextBlock { Text = author, Style = MusicUi.S("Small"), Margin = new Thickness(2, 1, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        var b = new Button { Style = MusicUi.S("Ghost"), Padding = new Thickness(0), Margin = new Thickness(8), Content = stack, ToolTip = title };
        b.Click += (_, _) => open();
        return b;
    }
}

/// <summary>One podcast: description, subscribe, episodes with position, download and played state.</summary>
public sealed class PodcastPage : MusicPage
{
    private readonly string _feedUrl;
    private readonly PodcastSearchHit? _hit;
    private PodcastFeed? _feed;
    public PodcastFeed? Feed => _feed;

    public PodcastPage(string feedUrl, PodcastSearchHit? hit = null)
    {
        _feedUrl = feedUrl;
        _hit = hit;
        Loaded += async (_, _) =>
        {
            Podcasts.Changed += OnChanged;
            MusicPlayer.StateChanged += OnChanged;
            if (_feed == null) await LoadAsync();
            else Build();
        };
        Unloaded += (_, _) => { Podcasts.Changed -= OnChanged; MusicPlayer.StateChanged -= OnChanged; };
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Build);

    private async Task LoadAsync()
    {
        Body.Children.Clear();
        Body.Children.Add(H1(_hit?.Title ?? Loc.T("Pod.Title")));
        Body.Children.Add(Muted(Loc.T("Common.Loading")));
        try { _feed = await Podcasts.GetFeedAsync(_feedUrl); }
        catch (Exception ex)
        {
            Log.Warn("podcast: " + ex.Message);
            Body.Children.Add(Muted(string.Format(Loc.T("Pod.Error"), ex.Message)));
            return;
        }
        Build();
    }

    private void Build()
    {
        if (_feed == null) return;
        var f = _feed;
        Body.Children.Clear();
        var row = new DockPanel();
        var img = new Image { Stretch = Stretch.UniformToFill, Width = 200, Height = 200 };
        Img.SetDecodeWidth(img, 300);
        Img.SetUrl(img, f.ImageUrl);
        var cover = new Border { Width = 200, Height = 200, CornerRadius = new CornerRadius(10), Background = MusicUi.B("Bg2"), ClipToBounds = true, Margin = new Thickness(0, 0, 26, 0), VerticalAlignment = VerticalAlignment.Top,
            Child = new Grid { Children = { MusicUi.Glyph("\uE720", 54, MusicUi.B("Fg3")), img } } };
        DockPanel.SetDock(cover, Dock.Left);
        row.Children.Add(cover);
        var info = new StackPanel();
        info.Children.Add(H1(f.Title));
        if (f.Author != null) info.Children.Add(Muted(f.Author));
        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 8) };
        var subscribed = Podcasts.IsSubscribed(f.FeedUrl);
        var latest = f.Episodes.FirstOrDefault(e => Podcasts.Position(e.Id)?.Played != true) ?? f.Episodes.FirstOrDefault();
        if (latest != null)
            buttons.Children.Add(MusicUi.TextButton(Loc.T("Pod.PlayLatest"), () => Play(f, latest, f.Episodes), primary: true, glyph: "\uE768"));
        buttons.Children.Add(subscribed
            ? MusicUi.TextButton(Loc.T("Pod.Unsubscribe"), () => Podcasts.Unsubscribe(f.FeedUrl), glyph: "\uE711")
            : MusicUi.TextButton(Loc.T("Pod.Subscribe"), async () =>
            {
                try { await Podcasts.SubscribeAsync(f.FeedUrl); }
                catch (Exception ex) { Log.Warn("subscribe: " + ex.Message); }
            }, glyph: "\uE710"));
        if (subscribed && Podcasts.Subscriptions.FirstOrDefault(s => s.FeedUrl == f.FeedUrl) is { } sub)
        {
            var auto = new CheckBox { Content = Loc.T("Pod.AutoDownload"), IsChecked = sub.AutoDownload, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Foreground = MusicUi.B("Fg") };
            auto.Click += (_, _) => { sub.AutoDownload = auto.IsChecked == true; AppState.SavePrefs(); };
            buttons.Children.Add(auto);
        }
        info.Children.Add(buttons);
        if (!string.IsNullOrWhiteSpace(f.Description))
            info.Children.Add(new TextBlock { Text = f.Description.Length > 600 ? f.Description[..600] + " …" : f.Description, TextWrapping = TextWrapping.Wrap, Foreground = MusicUi.B("Fg2"), MaxWidth = 820 });
        row.Children.Add(info);
        Body.Children.Add(row);
        Body.Children.Add(H2(string.Format(Loc.T("Pod.Episodes"), f.Episodes.Count)));
        foreach (var e in f.Episodes.Take(200)) Body.Children.Add(EpisodeRow(f, e, f.Episodes, showShow: false));
    }

    /// <summary>Plays an episode; the older ones follow in the queue.</summary>
    public static void Play(PodcastFeed f, PodcastEpisode e, List<PodcastEpisode> list)
    {
        var idx = list.IndexOf(e);
        var queue = list.Skip(Math.Max(0, idx)).Take(1).Concat(list.Skip(idx + 1).Take(20)).Select(x => Podcasts.ToItem(f, x)).ToList();
        _ = MusicPlayer.PlayAsync(queue);
    }

    public static FrameworkElement EpisodeRow(PodcastFeed f, PodcastEpisode e, List<PodcastEpisode> list, bool showShow)
    {
        var pos = Podcasts.Position(e.Id);
        var isCurrent = MusicPlayer.Current?.Id == e.Id;
        var g = new Grid { Margin = new Thickness(6, 0, 6, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var accent = MusicUi.B("Accent");
        UIElement icon = isCurrent ? MusicUi.Glyph(MusicPlayer.Paused ? "\uE768" : "\uE995", 14, accent)
            : pos?.Played == true ? MusicUi.Glyph("\uE73E", 14, MusicUi.B("Teal"))
            : MusicUi.Glyph("\uE768", 14, MusicUi.B("Fg3"));
        g.Children.Add(icon);
        var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        t.Children.Add(new TextBlock { Text = e.Title, Foreground = isCurrent ? accent : pos?.Played == true ? MusicUi.B("Fg2") : MusicUi.B("Fg"), FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis });
        var meta = new List<string>();
        if (showShow) meta.Add(f.Title);
        if (e.Published is DateTime d) meta.Add(d.ToLocalTime().ToString("d. MMM yyyy", Loc.Culture));
        if (e.Seconds is double s && s > 0) meta.Add(pos is { Played: false, Seconds: > 5 } ? string.Format(Loc.T("Pod.Left"), MusicUi.Time(s - pos.Seconds)) : MusicUi.Time(s));
        t.Children.Add(new TextBlock { Text = string.Join(" · ", meta), Style = MusicUi.S("Small") });
        if (pos is { Played: false, Seconds: > 5 } && e.Seconds is double total && total > 0)
            t.Children.Add(new ProgressBar { Value = 100 * pos.Seconds / total, Height = 3, Width = 220, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) });
        Grid.SetColumn(t, 1);
        g.Children.Add(t);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (Podcasts.LocalPath(e.Id) != null)
            tools.Children.Add(MusicUi.IconButton("\uE74D", Loc.T("Pod.DeleteDownload"), () => Podcasts.DeleteDownload(e.Id), 13));
        else if (Podcasts.IsDownloading(e.Id))
            tools.Children.Add(MusicUi.IconButton("\uE711", Loc.T("Pod.CancelDownload"), () => Podcasts.CancelDownload(e.Id), 13));
        else
            tools.Children.Add(MusicUi.IconButton("\uE896", Loc.T("Menu.Download"), async () =>
            {
                try { await Podcasts.DownloadAsync(f, e); }
                catch (Exception ex) { MessageBox.Show(string.Format(Loc.T("Pod.Error"), ex.Message), "Flimmer"); }
            }, 13));
        tools.Children.Add(MusicUi.IconButton(pos?.Played == true ? "\uE7A7" : "\uE73E", Loc.T(pos?.Played == true ? "Pod.MarkUnplayed" : "Pod.MarkPlayed"), () => Podcasts.SetPlayed(e.Id, pos?.Played != true), 13));
        tools.Children.Add(MusicUi.IconButton("\uE710", Loc.T("Music.AddToQueue"), () => MusicPlayer.AddToQueue(new[] { Podcasts.ToItem(f, e) }), 13));
        if (Podcasts.LocalPath(e.Id) != null)
        {
            var off = MusicUi.Glyph("\uE896", 12, MusicUi.B("Teal"));
            off.ToolTip = Loc.T("Common.Offline");
            off.Margin = new Thickness(6, 0, 0, 0);
            tools.Children.Insert(0, off);
        }
        Grid.SetColumn(tools, 2);
        g.Children.Add(tools);
        var b = new Button
        {
            Style = MusicUi.S("Ghost"), Content = g, Padding = new Thickness(0, 7, 0, 7), HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = e.Description is { Length: > 0 } desc ? (desc.Length > 400 ? desc[..400] + " …" : desc) : null,
            Background = isCurrent ? new SolidColorBrush(Color.FromArgb(0x22, 0xA6, 0x5C, 0xFF)) : Brushes.Transparent,
        };
        b.Click += (_, _) =>
        {
            if (isCurrent) MusicPlayer.TogglePause();
            else Play(f, e, list);
        };
        return b;
    }
}
