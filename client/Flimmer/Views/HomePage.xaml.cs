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
    }

    private async Task LoadAsync()
    {
        Rows.Children.Clear();
        _heroPool.Clear();
        if (!AppState.IsOnline || AppState.Api == null)
        {
            LoadOffline();
            return;
        }
        var api = AppState.Api;
        var prefs = AppState.Prefs;
        List<BaseItem> views;
        try { views = await api.GetViewsAsync(); }
        catch (Exception ex) { EmptyText.Text = ex.Message; EmptyText.Visibility = Visibility.Visible; return; }

        var order = prefs.HomeRows.Concat(new[] { "resume", "nextup", "favorites", "latest" }).Distinct().Where(r => !prefs.HiddenHomeRows.Contains(r));
        foreach (var row in order)
        {
            try
            {
                switch (row)
                {
                    case "resume":
                        AddRow(Loc.T("Home.Resume"), Items.Decorate(await api.GetResumeAsync()), wide: true);
                        break;
                    case "nextup":
                        AddRow(Loc.T("Home.NextUp"), Items.Decorate(await api.GetNextUpAsync()), wide: true);
                        break;
                    case "favorites":
                        AddRow(Loc.T("Home.Favorites"), Items.Decorate(await api.GetFavoritesAsync()), wide: false);
                        break;
                    case "latest":
                        foreach (var v in views.Where(v => v.CollectionType is "movies" or "tvshows" or "music" or "homevideos" or "musicvideos" or null))
                        {
                            var latest = Items.Decorate(await api.GetLatestAsync(v.Id));
                            AddRow(string.Format(Loc.T("Home.Latest"), v.Name), latest, wide: false, more: v);
                            if (v.CollectionType is "movies" or "tvshows") _heroPool.AddRange(latest.Where(i => i.BackdropUrl != null));
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"home row {row}: {ex.Message}");
            }
        }
        if (Rows.Children.Count == 0)
        {
            EmptyText.Text = Loc.T("Home.Empty");
            EmptyText.Visibility = Visibility.Visible;
        }
        ShowHero();
    }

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

    private void ShowHero()
    {
        if (_heroPool.Count == 0) { Hero.Visibility = Visibility.Collapsed; return; }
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
