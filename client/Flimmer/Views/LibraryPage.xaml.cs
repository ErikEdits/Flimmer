using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Flimmer.Core;

namespace Flimmer.Views;

/// <summary>Grid/list of a library, a person's titles, a genre, favourites or the watch history.</summary>
public partial class LibraryPage : Page
{
    private const int PageSize = 120;
    private readonly BaseItem? _view;
    private readonly BaseItem? _person;
    private readonly BaseItem? _genre;
    private readonly ObservableCollection<BaseItem> _items = new();
    private int _total;
    private bool _loading;
    private int _generation;
    private bool _ready;

    public string Mode { get; }
    public string? ViewId => _view?.Id;

    public LibraryPage(BaseItem? view = null, BaseItem? person = null, BaseItem? genre = null, string? mode = null)
    {
        InitializeComponent();
        _view = view;
        _person = person;
        _genre = genre;
        Mode = mode ?? (person != null ? "person" : genre != null ? "genre" : "library");
        Grid.ItemsSource = _items;
        ItemContextMenu.Attach(Grid);

        TitleText.Text = Mode switch
        {
            "favorites" => Loc.T("Nav.Favorites"),
            "history" => Loc.T("Nav.History"),
            "person" => person!.Name,
            "genre" => genre!.Name,
            _ => view?.Name ?? "",
        };

        foreach (var (key, label) in new[]
                 {
                     ("SortName", Loc.T("Lib.SortName")), ("DateCreated", Loc.T("Lib.SortAdded")), ("PremiereDate,ProductionYear", Loc.T("Lib.SortYear")),
                     ("CommunityRating", Loc.T("Lib.SortRating")), ("DatePlayed", Loc.T("Lib.SortPlayed")), ("Runtime", Loc.T("Lib.SortRuntime")), ("Random", Loc.T("Lib.SortRandom")),
                 })
            SortBox.Items.Add(new ComboBoxItem { Content = label, Tag = key });
        SortBox.SelectedIndex = Mode == "history" ? 4 : 0;
        SortDesc.IsChecked = Mode == "history";

        DecadeBox.Items.Add(new ComboBoxItem { Content = Loc.T("Lib.AllYears"), Tag = "" });
        for (var d = DateTime.Now.Year / 10 * 10; d >= 1920; d -= 10)
            DecadeBox.Items.Add(new ComboBoxItem { Content = $"{d}er", Tag = string.Join(",", Enumerable.Range(d, 10)) });
        DecadeBox.SelectedIndex = 0;

        GenreBox.Items.Add(new ComboBoxItem { Content = Loc.T("Lib.AllGenres"), Tag = "" });
        GenreBox.SelectedIndex = 0;
        GenreBox.Visibility = Mode == "genre" ? Visibility.Collapsed : Visibility.Visible;

        Letters.ItemsSource = new[] { "#" }.Concat(Enumerable.Range('A', 26).Select(c => ((char)c).ToString()));
        Letters.Visibility = Mode == "library" ? Visibility.Visible : Visibility.Collapsed;

        SizeSlider.Value = AppState.Device.PosterSize;
        ApplyViewMode();

        Loaded += async (_, _) =>
        {
            if (_ready) return; // coming back via "Back": keep the list
            _ready = true;
            if (_view != null && AppState.Api != null && AppState.IsOnline)
            {
                try
                {
                    foreach (var g in await AppState.Api.GetGenresAsync(_view.Id))
                        GenreBox.Items.Add(new ComboBoxItem { Content = g.Name, Tag = g.Id });
                }
                catch { }
            }
            await ReloadAsync();
        };
    }

    private string IncludeTypes => _view?.CollectionType switch
    {
        "movies" => "Movie",
        "tvshows" => "Series",
        "music" => "MusicAlbum",
        "boxsets" => "BoxSet",
        "musicvideos" => "MusicVideo",
        "homevideos" => "Video,Photo",
        "playlists" => "Playlist",
        "books" => "Book",
        _ => Mode is "favorites" ? "Movie,Series,Episode,BoxSet,MusicAlbum" : Mode is "history" ? "Movie,Episode" : "Movie,Series",
    };

    private string BuildQuery(int start, string? nameStartsWith = null)
    {
        var sort = (string)((ComboBoxItem)SortBox.SelectedItem).Tag;
        var q = $"startIndex={start}&limit={PageSize}&recursive=true&fields={JellyfinApi.DefaultFields}&enableImageTypes=Primary,Backdrop,Thumb&imageTypeLimit=1" +
                $"&sortBy={sort},SortName&sortOrder={(SortDesc.IsChecked == true ? "Descending" : "Ascending")}&includeItemTypes={IncludeTypes}";
        if (_view != null) q += $"&parentId={_view.Id}";
        if (_person != null) q += $"&personIds={_person.Id}";
        if (_genre != null) q += $"&genreIds={_genre.Id}";
        if (Mode == "favorites") q += "&filters=IsFavorite";
        if (Mode == "history") q += "&filters=IsPlayed";
        var filters = new List<string>();
        if (UnplayedOnly.IsChecked == true) filters.Add("IsUnplayed");
        if (filters.Count > 0) q += "&filters=" + string.Join(",", filters);
        if (GenreBox.SelectedItem is ComboBoxItem { Tag: string g } && g.Length > 0) q += $"&genreIds={g}";
        if (DecadeBox.SelectedItem is ComboBoxItem { Tag: string y } && y.Length > 0) q += $"&years={y}";
        if (Only4k.IsChecked == true) q += "&is4K=true";
        if (nameStartsWith != null) q += nameStartsWith == "#" ? "&nameLessThan=A" : $"&nameStartsWith={nameStartsWith}";
        return q;
    }

    private async Task ReloadAsync(string? letter = null)
    {
        var gen = ++_generation;
        _items.Clear();
        _total = 0;
        EmptyText.Visibility = Visibility.Collapsed;
        if (!AppState.IsOnline || AppState.Api == null)
        {
            EmptyText.Text = Loc.T("Offline.NotAvailable");
            EmptyText.Visibility = Visibility.Visible;
            return;
        }
        await LoadMoreAsync(gen, letter);
        if (_items.Count == 0)
        {
            EmptyText.Text = Loc.T("Lib.Empty");
            EmptyText.Visibility = Visibility.Visible;
        }
    }

    private string? _letter;

    private async Task LoadMoreAsync(int gen, string? letter = null)
    {
        if (_loading) return;
        _letter = letter ?? _letter;
        _loading = true;
        Busy.Visibility = Visibility.Visible;
        try
        {
            var res = await AppState.Api!.GetItemsAsync(BuildQuery(_items.Count, _letter));
            if (gen != _generation) return;
            _total = res.TotalRecordCount;
            foreach (var i in res.Items) _items.Add(Items.Decorate(i));
            Count.Text = string.Format(Loc.T("Lib.Count"), _total);
        }
        catch (Exception ex)
        {
            EmptyText.Text = ex.Message;
            EmptyText.Visibility = Visibility.Visible;
        }
        finally
        {
            _loading = false;
            Busy.Visibility = Visibility.Collapsed;
        }
    }

    private async void Scroller_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!_ready || _loading || _items.Count >= _total) return;
        if (Scroller.VerticalOffset + Scroller.ViewportHeight > Scroller.ExtentHeight - 900)
            await LoadMoreAsync(_generation);
    }

    private async void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _letter = null;
        await ReloadAsync();
    }

    private async void Letter_Click(object sender, RoutedEventArgs e)
    {
        var l = (string)((Button)sender).Content;
        _letter = null;
        await ReloadAsync(l);
    }

    private void Size_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        UiScale.Instance.PosterWidth = Math.Round(e.NewValue);
        AppState.Device.PosterSize = (int)Math.Round(e.NewValue);
        AppState.Device.Save();
    }

    private void ViewToggle_Click(object sender, RoutedEventArgs e)
    {
        AppState.Device.LibraryView = AppState.Device.LibraryView == "list" ? "grid" : "list";
        AppState.Device.Save();
        ApplyViewMode();
    }

    private void ApplyViewMode()
    {
        var list = AppState.Device.LibraryView == "list";
        Grid.ItemTemplate = (DataTemplate)(list ? Resources["ListRow"] : FindResource("PosterCard"));
        Grid.ItemsPanel = list
            ? new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)))
            : new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        ViewToggle.Content = list ? "\uE80A" : "\uE8FD";
        SizeSlider.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
    }
}
