using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Flimmer.Core;

namespace Flimmer.Views;

public partial class SearchPage : Page
{
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private CancellationTokenSource? _cts;

    public SearchPage()
    {
        InitializeComponent();
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await SearchAsync(Box.Text.Trim()); };
        Loaded += (_, _) => Box.Focus();
    }

    private void Box_TextChanged(object sender, TextChangedEventArgs e)
    {
        _debounce.Stop();
        _debounce.Start();
    }

    private async Task SearchAsync(string term)
    {
        _cts?.Cancel();
        Results.Children.Clear();
        if (term.Length < 2 || AppState.Api == null || !AppState.IsOnline) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        try
        {
            var itemsTask = AppState.Api.SearchAsync(term, ct);
            var peopleTask = AppState.Api.SearchPeopleAsync(term, ct);
            var items = Items.Decorate(await itemsTask);
            var people = await peopleTask;
            if (ct.IsCancellationRequested) return;
            AddGroup(Loc.T("Common.Movies"), items.Where(i => i.Type == "Movie").ToList(), "PosterCard");
            AddGroup(Loc.T("Common.SeriesPl"), items.Where(i => i.Type == "Series").ToList(), "PosterCard");
            AddGroup(Loc.T("Common.Episodes"), items.Where(i => i.Type == "Episode").ToList(), "WideCard");
            AddGroup(Loc.T("Common.Collections"), items.Where(i => i.Type == "BoxSet").ToList(), "PosterCard");
            AddGroup(Loc.T("Common.Music"), items.Where(i => i.Type is "MusicAlbum" or "Audio" or "MusicArtist").ToList(), "PosterCard");
            foreach (var p in people)
            {
                p.Type = "Person";
                if (p.ImageTags.TryGetValue("Primary", out var tag)) p.PosterUrl = AppState.Api.ImageUrl(p.Id, "Primary", tag, 360);
                p.Subtitle = Loc.T("Search.Person");
            }
            AddGroup(Loc.T("Search.People"), people, "PosterCard");
            if (Results.Children.Count == 0)
                Results.Children.Add(new TextBlock { Text = Loc.T("Search.None"), Style = (Style)FindResource("Muted"), Margin = new Thickness(6, 20, 0, 0) });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Results.Children.Add(new TextBlock { Text = ex.Message, Foreground = (System.Windows.Media.Brush)FindResource("Danger"), Margin = new Thickness(6) });
        }
    }

    private void AddGroup(string title, List<BaseItem> items, string template)
    {
        if (items.Count == 0) return;
        Results.Children.Add(new TextBlock { Text = $"{title} ({items.Count})", Style = (Style)FindResource("H2"), Margin = new Thickness(6, 20, 0, 4) });
        var ic = new ItemsControl { ItemsSource = items, ItemTemplate = (DataTemplate)FindResource(template) };
        ic.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        ItemContextMenu.Attach(ic);
        Results.Children.Add(ic);
    }
}
