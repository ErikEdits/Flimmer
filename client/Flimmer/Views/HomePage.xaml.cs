using System.Windows;
using System.Windows.Controls;
using Flimmer.Core;

namespace Flimmer.Views;

public partial class HomePage : Page
{
    private readonly List<BaseItem> _heroPool = new();
    private BaseItem? _hero;

    public HomePage()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadAsync();
        Unloaded += (_, _) => _retry?.Stop();
    }

    // A server that has only just become reachable (still starting: 503, VPN just connected) often fails the
    // first requests: the page then tries again by itself instead of keeping the error.
    private System.Windows.Threading.DispatcherTimer? _retry;
    private int _retries;

    private void RetryLater()
    {
        if (!AppState.IsOnline || _retries >= 12) return;
        _retries++;
        if (_retry == null)
        {
            _retry = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _retry.Tick += async (_, _) =>
            {
                _retry.Stop();
                if (!IsLoaded) return;
                Log.Info($"home: loading again (try {_retries + 1})");
                await LoadAsync();
            };
        }
        _retry.Start();
    }

    private int _gen; // newest load; an older one that is still running stops when it notices

    private async Task LoadAsync()
    {
        var gen = ++_gen;
        _retry?.Stop();
        Rows.Children.Clear();
        _heroPool.Clear();
        EmptyText.Visibility = Visibility.Collapsed; // the page may be loaded again (offline → online)
        if (!AppState.IsOnline || AppState.Api == null)
        {
            LoadOffline();
            return;
        }
        var api = AppState.Api;
        var prefs = AppState.Prefs;
        List<BaseItem> views;
        try { views = await api.GetViewsAsync(); }
        catch (Exception ex)
        {
            if (gen != _gen) return;
            EmptyText.Text = ex.Message;
            EmptyText.Visibility = Visibility.Visible;
            Hero.Visibility = Visibility.Collapsed;
            RetryLater();
            return;
        }
        if (gen != _gen) return;
        var failed = 0;
        AddPluginSections(Flimmer.Plugins.HomePosition.Top);

        // "My media" (library tiles, like Jellyfin) comes first unless the user moved it
        var saved = prefs.HomeRows.Contains("libraries") ? prefs.HomeRows : new[] { "libraries" }.Concat(prefs.HomeRows).ToList();
        var order = saved.Concat(new[] { "libraries", "resume", "nextup", "favorites", "latest" }).Distinct().Where(r => !prefs.HiddenHomeRows.Contains(r));
        foreach (var row in order)
        {
            try
            {
                switch (row)
                {
                    case "libraries":
                        AddLibraryTiles(views);
                        break;
                    case "resume":
                        var resume = Items.Decorate(await api.GetResumeAsync());
                        if (gen != _gen) return;
                        AddRow(Loc.T("Home.Resume"), resume, wide: true);
                        break;
                    case "nextup":
                        var nextUp = Items.Decorate(await api.GetNextUpAsync());
                        if (gen != _gen) return;
                        AddRow(Loc.T("Home.NextUp"), nextUp, wide: true);
                        break;
                    case "favorites":
                        var favs = Items.Decorate(await api.GetFavoritesAsync());
                        if (gen != _gen) return;
                        AddRow(Loc.T("Home.Favorites"), favs, wide: false);
                        break;
                    case "latest":
                        foreach (var v in views.Where(v => v.CollectionType is "movies" or "tvshows" or "music" or "homevideos" or "musicvideos" or null))
                        {
                            var latest = Items.Decorate(await api.GetLatestAsync(v.Id));
                            if (gen != _gen) return;
                            AddRow(string.Format(Loc.T("Home.Latest"), v.Name), latest, wide: false, more: v);
                            if (v.CollectionType is "movies" or "tvshows") _heroPool.AddRange(latest.Where(i => i.BackdropUrl != null));
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                if (gen != _gen) return;
                failed++;
                Log.Warn($"home row {row}: {ex.Message}");
            }
        }
        failed += await AddPluginRowsAsync(gen);
        if (gen != _gen) return;
        AddPluginSections(Flimmer.Plugins.HomePosition.Bottom);
        if (Rows.Children.Count == 0)
        {
            EmptyText.Text = Loc.T("Home.Empty");
            EmptyText.Visibility = Visibility.Visible;
        }
        if (failed > 0) RetryLater();
        else _retries = 0;
        ShowHero();
    }

    // ------------------------------------------------------------ plugins

    /// <summary>Rows of plugins: they give Jellyfin IDs, the cards are Flimmer's own.</summary>
    private async Task<int> AddPluginRowsAsync(int gen)
    {
        var failed = 0;
        foreach (var row in Core.Plugins.PluginRegistry.Of<Core.Plugins.PluginRegistry.HomeRow>())
        {
            if (AppState.Api is not { } api) break;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var ids = await Core.Plugins.PluginManager.GuardAsync<IReadOnlyList<string>>(row.Owner, "home row " + row.Title, () => row.Load(cts.Token), Array.Empty<string>());
            if (gen != _gen) return failed;
            var wanted = ids.Where(i => !string.IsNullOrWhiteSpace(i)).Distinct().Take(60).ToList();
            if (wanted.Count == 0) continue;
            try
            {
                var res = await api.GetItemsAsync($"ids={string.Join(',', wanted.Select(Uri.EscapeDataString))}&fields={JellyfinApi.DefaultFields}");
                if (gen != _gen) return failed;
                var byId = res.Items.ToDictionary(i => i.Id);
                var items = wanted.Where(byId.ContainsKey).Select(i => Items.Decorate(byId[i])).ToList();
                AddRow(row.Title, items, row.Wide);
            }
            catch (Exception ex)
            {
                failed++;
                Log.Warn($"home row of plugin {row.Owner}: {ex.Message}");
            }
        }
        return failed;
    }

    private void AddPluginSections(Flimmer.Plugins.HomePosition where)
    {
        foreach (var sec in Core.Plugins.PluginRegistry.Of<Core.Plugins.PluginRegistry.HomeSection>().Where(s => s.Position == where))
        {
            var el = Core.Plugins.PluginManager.Guard<FrameworkElement?>(sec.Owner, "home section", () => sec.Create(), null);
            if (el == null) continue;
            if (el.Parent is Panel old) old.Children.Remove(el);
            el.Margin = el.Margin == default ? new Thickness(6, 22, 28, 4) : el.Margin;
            Rows.Children.Add(el);
        }
    }

    /// <summary>Test hook (UiScript pageinfo): the row titles and the empty text.</summary>
    internal string ScriptDescribe() =>
        string.Join(" | ", Rows.Children.OfType<DockPanel>().Select(d => d.Children.OfType<TextBlock>().FirstOrDefault()?.Text))
        + (EmptyText.Visibility == Visibility.Visible ? " / empty: " + EmptyText.Text : "");

    private void LoadOffline()
    {
        var downloads = OfflineStore.AllDownloads().Where(d => d.FileAvailable).ToList();
        var items = downloads.Select(d => Items.Decorate(d.Item)).ToList();
        AddRow(Loc.T("Home.Resume"), items.Where(i => i.HasProgress).ToList(), wide: true);
        var series = OfflineStore.Data.Series.Values.Select(s => Items.Decorate(s.Item)).ToList();
        AddRow(Loc.T("Home.OfflineSeries"), series, wide: false);
        AddRow(Loc.T("Home.OfflineMovies"), items.Where(i => !i.IsEpisode && i.Type != "Audio").ToList(), wide: false);
        AddRow(Loc.T("Music.OfflineAlbums"), MusicUi.OfflineAlbums(), wide: false);
        if (downloads.Count == 0)
        {
            EmptyText.Text = Loc.T("Home.OfflineEmpty");
            EmptyText.Visibility = Visibility.Visible;
        }
        Hero.Visibility = Visibility.Collapsed;
    }

    private void AddRow(string title, List<BaseItem> items, bool wide, BaseItem? more = null)
    {
        if (items.Count == 0) return;
        var header = new DockPanel { Margin = new Thickness(6, 22, 28, 4) };
        if (more != null)
        {
            var b = new Button { Content = Loc.T("Home.ShowAll"), Style = (Style)FindResource("Ghost"), Padding = new Thickness(10, 4, 10, 4) };
            DockPanel.SetDock(b, Dock.Right);
            b.Click += (_, _) => Nav.Open(more);
            header.Children.Add(b);
        }
        header.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("H2"), Margin = new Thickness(0) });
        Rows.Children.Add(header);

        var panel = new FrameworkElementFactory(typeof(VirtualizingStackPanel));
        panel.SetValue(VirtualizingStackPanel.OrientationProperty, Orientation.Horizontal);
        var list = new ItemsControl
        {
            ItemsSource = items,
            ItemTemplate = (DataTemplate)FindResource(wide ? "WideCard" : "PosterCard"),
            ItemsPanel = new ItemsPanelTemplate(panel),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        ItemContextMenu.Attach(list);
        var sv = new ScrollViewer { Content = list, Style = (Style)FindResource("HScroll"), Margin = new Thickness(0, 0, 0, 0) };
        // vertical wheel scrolls the page, shift+wheel scrolls the row
        sv.PreviewMouseWheel += (_, e) =>
        {
            if (System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Shift)
                sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
            else
                Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - e.Delta);
            e.Handled = true;
        };
        Rows.Children.Add(sv);
    }

    /// <summary>"My media": one wide tile per library (picture from the server, else an icon).</summary>
    private void AddLibraryTiles(List<BaseItem> views)
    {
        if (views.Count == 0 || AppState.Api == null) return;
        Rows.Children.Add(new TextBlock { Text = Loc.T("Home.MyMedia"), Style = (Style)FindResource("H2"), Margin = new Thickness(6, 22, 28, 8) });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
        foreach (var v in views)
        {
            var view = v;
            var img = new Image { Stretch = System.Windows.Media.Stretch.UniformToFill };
            var face = new Grid { Width = 248, Height = 140, ClipToBounds = true };
            face.Children.Add(new Border
            {
                Background = (System.Windows.Media.Brush)FindResource("Bg3"),
                Child = new TextBlock
                {
                    Text = LibraryGlyph(v.CollectionType), FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 44, Foreground = (System.Windows.Media.Brush)FindResource("Fg3"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            });
            face.Children.Add(img);
            if (v.ImageTags.TryGetValue("Primary", out var tag)) Img.SetUrl(img, AppState.Api.ImageUrl(v.Id, "Primary", tag, maxWidth: 500));
            var card = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = face };
            card.Clip = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, 248, 140), 8, 8);
            var stack = new StackPanel();
            stack.Children.Add(card);
            stack.Children.Add(new TextBlock { Text = v.Name, Margin = new Thickness(2, 8, 0, 0), FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 248 });
            var b = new Button { Content = stack, Style = (Style)FindResource("Ghost"), Padding = new Thickness(0), Margin = new Thickness(0, 0, 16, 0), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = v.Name };
            b.Click += (_, _) => Nav.Open(view);
            row.Children.Add(b);
        }
        var sv = new ScrollViewer { Content = row, Style = (Style)FindResource("HScroll") };
        sv.PreviewMouseWheel += (_, e) =>
        {
            if (System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Shift) sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
            else Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - e.Delta);
            e.Handled = true;
        };
        Rows.Children.Add(sv);
    }

    public static string LibraryGlyph(string? collectionType) => collectionType switch
    {
        "movies" => "\uE8B2", "tvshows" => "\uE7F4", "music" => "\uE8D6", "boxsets" => "\uE8F1", "livetv" => "\uE7F4",
        "homevideos" or "photos" => "\uEB9F", "books" => "\uE82D", "musicvideos" => "\uE8B2", "playlists" => "\uE90B", _ => "\uE8B7",
    };

    private void ShowHero()
    {
        if (_heroPool.Count == 0 || Core.Plugins.PluginRegistry.IsHidden("home.hero")) { Hero.Visibility = Visibility.Collapsed; return; }
        _hero = _heroPool[Random.Shared.Next(_heroPool.Count)];
        Hero.Visibility = Visibility.Visible;
        Img.SetUrl(HeroImage, _hero.BackdropUrl);
        HeroTag.Text = _hero.Type == "Series" ? Loc.T("Common.Series") : _hero.Type == "Movie" ? Loc.T("Common.Movie") : "";
        HeroTitle.Text = _hero.IsEpisode ? _hero.SeriesName : _hero.Name;
        HeroMeta.Text = string.Join("  ·  ", new[] { _hero.ProductionYear?.ToString(), _hero.OfficialRating, _hero.RuntimeText,
            _hero.CommunityRating is double r ? $"★ {r:0.0}" : null, string.Join(", ", _hero.Genres.Take(3)) }.Where(s => !string.IsNullOrEmpty(s)));
        HeroOverview.Text = _hero.Overview ?? "";
    }

    private void HeroPlay_Click(object sender, RoutedEventArgs e) { if (_hero != null) Nav.Play(_hero); }
    private void HeroInfo_Click(object sender, RoutedEventArgs e) { if (_hero != null) Nav.Open(_hero); }
    private void HeroShuffle_Click(object sender, RoutedEventArgs e) => ShowHero();
}
