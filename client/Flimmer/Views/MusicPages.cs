using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Flimmer.Core;
using Flimmer.Player;

namespace Flimmer.Views;

/// <summary>Small builders shared by the music pages and the play bar.</summary>
public static class MusicUi
{
    public static Brush B(string key) => (Brush)Application.Current.FindResource(key);
    public static Style S(string key) => (Style)Application.Current.FindResource(key);

    public static TextBlock Glyph(string g, double size = 16, Brush? fg = null) => new()
    {
        Text = g, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size,
        Foreground = fg ?? B("Fg"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
    };

    public static Button IconButton(string glyph, string tip, Action click, double size = 16)
    {
        var b = new Button { Style = S("Icon"), Content = Glyph(glyph, size), ToolTip = tip, Margin = new Thickness(2, 0, 2, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    public static Button TextButton(string text, Action click, bool primary = false, string? glyph = null)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph != null) content.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = content, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(14, 7, 14, 7) };
        if (primary) b.Style = S("Primary");
        b.Click += (_, _) => click();
        return b;
    }

    public static string Time(double sec)
    {
        if (double.IsNaN(sec) || sec < 0) sec = 0;
        var t = TimeSpan.FromSeconds(sec);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    public static string Ticks(long? ticks) => ticks is long t ? Time(t / (double)TimeSpan.TicksPerSecond) : "";

    /// <summary>Square card for albums (round for artists). Click opens it; Tag carries the item for the context menu.</summary>
    public static Button Card(BaseItem item, double size = 168, bool round = false)
    {
        var img = new Image { Stretch = Stretch.UniformToFill, Width = size, Height = size };
        Img.SetDecodeWidth(img, (int)(size * 1.5));
        Img.SetUrl(img, item.PosterUrl);
        var placeholder = Glyph(item.Type == "MusicArtist" ? "\uE77B" : "\uE8D6", 46, B("Fg3"));
        var frame = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(round ? size / 2 : 8), Background = B("Bg2"), ClipToBounds = true,
            Child = new Grid { Children = { placeholder, img } },
        };
        if (round) frame.Clip = new EllipseGeometry(new Point(size / 2, size / 2), size / 2, size / 2);
        var stack = new StackPanel { Width = size };
        stack.Children.Add(frame);
        stack.Children.Add(new TextBlock { Text = item.Name, Margin = new Thickness(2, 8, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13, HorizontalAlignment = round ? HorizontalAlignment.Center : HorizontalAlignment.Left });
        if (!string.IsNullOrEmpty(item.Subtitle))
            stack.Children.Add(new TextBlock { Text = item.Subtitle, Style = S("Small"), Margin = new Thickness(2, 1, 2, 0), HorizontalAlignment = round ? HorizontalAlignment.Center : HorizontalAlignment.Left });
        var b = new Button { Style = S("Ghost"), Padding = new Thickness(0), Margin = new Thickness(8), Content = stack, Tag = item, ToolTip = item.Name };
        b.Click += (_, _) => Nav.Open(item);
        return b;
    }

    /// <summary>One song as a row: number, title (+artist), album, length. Click plays.</summary>
    public static Button TrackRow(BaseItem t, string number, bool showAlbum, Action play, bool isCurrent)
    {
        var g = new Grid { Margin = new Thickness(6, 0, 6, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        if (showAlbum) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
        var accent = B("Accent");
        UIElement num = isCurrent ? Glyph(MusicPlayer.Paused ? "\uE768" : "\uE995", 14, accent) : new TextBlock { Text = number, Foreground = B("Fg3"), VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(num);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = t.Name, Foreground = isCurrent ? accent : B("Fg"), TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal });
        var artists = string.Join(", ", t.Artists ?? new());
        if (artists.Length > 0) titles.Children.Add(new TextBlock { Text = artists, Style = S("Small") });
        Grid.SetColumn(titles, 1);
        g.Children.Add(titles);
        var col = 2;
        if (showAlbum)
        {
            var album = new TextBlock { Text = t.Album ?? "", Foreground = B("Fg2"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 0, 0) };
            Grid.SetColumn(album, col++);
            g.Children.Add(album);
        }
        if (OfflineStore.Get(t.Id) is { FileAvailable: true })
        {
            var dl = Glyph("\uE896", 12, B("Teal"));
            dl.ToolTip = Loc.T("Common.Offline");
            Grid.SetColumn(dl, col);
            g.Children.Add(dl);
        }
        col++;
        var len = new TextBlock { Text = Ticks(t.RunTimeTicks), Foreground = B("Fg3"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(len, col);
        g.Children.Add(len);
        var b = new Button
        {
            Style = S("Ghost"), Content = g, Tag = t, Padding = new Thickness(0, 7, 0, 7), HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = isCurrent ? new SolidColorBrush(Color.FromArgb(0x22, 0xA6, 0x5C, 0xFF)) : Brushes.Transparent,
        };
        b.Click += (_, _) => play();
        return b;
    }

    public static string Meta(BaseItem album, List<BaseItem> tracks)
    {
        var parts = new List<string>();
        if (album.ProductionYear is int y) parts.Add(y.ToString());
        parts.Add(string.Format(Loc.T("Music.TrackCount"), tracks.Count));
        var ticks = tracks.Sum(x => x.RunTimeTicks ?? 0);
        if (ticks > 0) parts.Add(Ticks(ticks));
        return string.Join(" · ", parts);
    }

    /// <summary>Albums of downloaded songs, for offline use.</summary>
    public static List<BaseItem> OfflineAlbums()
    {
        var songs = OfflineStore.AllDownloads().Where(d => d.FileAvailable && d.Item.Type == "Audio").Select(d => d.Item).ToList();
        var list = new List<BaseItem>();
        foreach (var grp in songs.GroupBy(s => s.AlbumId ?? s.Album ?? ""))
        {
            var first = grp.First();
            BaseItem album = first.AlbumId != null && OfflineStore.Data.Albums.TryGetValue(first.AlbumId, out var a)
                ? a.Item
                : new BaseItem { Id = first.AlbumId ?? "", Type = "MusicAlbum", Name = first.Album ?? "?", AlbumArtist = first.AlbumArtist };
            list.Add(Items.Decorate(album));
        }
        return list.OrderBy(a => a.Name).ToList();
    }
}

/// <summary>Base for the music pages: scrolling body, right-click menus.</summary>
public abstract class MusicPage : Page
{
    protected readonly StackPanel Body = new() { Margin = new Thickness(70, 22, 28, 40) };

    protected MusicPage()
    {
        Foreground = MusicUi.B("Fg");
        Content = new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        ItemContextMenu.Attach(Body);
        Loaded += (_, _) => { MusicPlayer.StateChanged += OnMusicState; };
        Unloaded += (_, _) => { MusicPlayer.StateChanged -= OnMusicState; };
    }

    protected virtual void OnMusicState() { }

    protected static TextBlock H1(string text) => new() { Text = text, Style = MusicUi.S("H1"), TextWrapping = TextWrapping.Wrap };
    protected static TextBlock H2(string text) => new() { Text = text, Style = MusicUi.S("H2"), Margin = new Thickness(0, 22, 0, 8) };
    protected static TextBlock Muted(string text) => new() { Text = text, Style = MusicUi.S("Muted"), Margin = new Thickness(0, 4, 0, 4), TextWrapping = TextWrapping.Wrap };
}

/// <summary>A music library: albums, artists, songs and genres.</summary>
public sealed class MusicLibraryPage : MusicPage
{
    private readonly BaseItem? _view;
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 6) };
    private readonly StackPanel _content = new();
    private string _tab = "albums";
    private List<BaseItem> _songs = new();

    public string? ViewId => _view?.Id;

    public MusicLibraryPage(BaseItem? view)
    {
        _view = view;
        var head = new DockPanel();
        var shuffle = MusicUi.TextButton(Loc.T("Music.ShuffleAll"), async () => await ShuffleAllAsync(), primary: true, glyph: "\uE8B1");
        DockPanel.SetDock(shuffle, Dock.Right);
        shuffle.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(shuffle);
        head.Children.Add(H1(view?.Name ?? Loc.T("Common.Music")));
        Body.Children.Add(head);
        Body.Children.Add(_tabs);
        Body.Children.Add(_content);
        BuildTabs();
        Loaded += async (_, _) => await LoadAsync();
    }

    private void BuildTabs()
    {
        _tabs.Children.Clear();
        foreach (var (key, text) in new[] { ("albums", "Music.Albums"), ("artists", "Music.Artists"), ("songs", "Music.Songs"), ("genres", "Music.Genres") })
        {
            var active = key == _tab;
            var b = new Button
            {
                Style = MusicUi.S("Ghost"), Content = Loc.T(text), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 6, 0),
                Foreground = active ? MusicUi.B("Fg") : MusicUi.B("Fg2"), FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                BorderBrush = MusicUi.B("Accent"), BorderThickness = new Thickness(0, 0, 0, active ? 2 : 0),
            };
            b.Click += async (_, _) => { _tab = key; BuildTabs(); await LoadAsync(); };
            _tabs.Children.Add(b);
        }
    }

    private bool Online => AppState.IsOnline && AppState.Api != null && _view != null;

    private async Task LoadAsync()
    {
        _content.Children.Clear();
        _content.Children.Add(Muted(Loc.T("Common.Loading")));
        try
        {
            var api = AppState.Api;
            _content.Children.Clear();
            switch (_tab)
            {
                case "albums":
                    Wrap(Online ? Items.Decorate(await api!.GetMusicAsync(_view!.Id, "MusicAlbum")) : MusicUi.OfflineAlbums(), false);
                    break;
                case "artists":
                    List<BaseItem> artists = Online
                        ? Items.Decorate(await api!.GetMusicArtistsAsync(_view!.Id))
                        : MusicUi.OfflineAlbums().GroupBy(a => a.AlbumArtist ?? "?").Select(g => new BaseItem { Id = "offline:" + g.Key, Type = "MusicArtist", Name = g.Key, PosterUrl = g.First().PosterUrl }).ToList();
                    foreach (var a in artists) a.Subtitle = "";
                    Wrap(artists, true);
                    break;
                case "songs":
                    _songs = Online
                        ? Items.Decorate(await api!.GetMusicAsync(_view!.Id, "Audio", "Album,ParentIndexNumber,IndexNumber", 1000))
                        : OfflineStore.AllDownloads().Where(d => d.FileAvailable && d.Item.Type == "Audio").Select(d => Items.Decorate(d.Item)).OrderBy(i => i.Album).ThenBy(i => i.IndexNumber).ToList();
                    RenderSongs();
                    break;
                case "genres":
                    if (!Online) { _content.Children.Add(Muted(Loc.T("Music.OnlineOnly"))); break; }
                    var genres = await api!.GetGenresAsync(_view!.Id);
                    var chips = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
                    var albums = new StackPanel();
                    foreach (var g in genres)
                    {
                        var genre = g;
                        var chip = new Button { Content = g.Name, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(14, 6, 14, 6) };
                        chip.Click += async (_, _) =>
                        {
                            albums.Children.Clear();
                            albums.Children.Add(H2(genre.Name));
                            var list = Items.Decorate(await api.GetMusicAsync(_view.Id, "MusicAlbum", "SortName", 500, "&genreIds=" + genre.Id));
                            var wp = new WrapPanel();
                            foreach (var a in list) wp.Children.Add(MusicUi.Card(a));
                            albums.Children.Add(wp);
                        };
                        chips.Children.Add(chip);
                    }
                    _content.Children.Add(chips);
                    _content.Children.Add(albums);
                    if (genres.Count == 0) _content.Children.Add(Muted(Loc.T("Common.Empty")));
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("music library: " + ex.Message);
            _content.Children.Clear();
            _content.Children.Add(Muted(ex.Message));
        }
    }

    private void Wrap(List<BaseItem> items, bool round)
    {
        var wp = new WrapPanel { Margin = new Thickness(-8, 0, 0, 0) };
        foreach (var i in items) wp.Children.Add(MusicUi.Card(i, round ? 150 : 168, round));
        _content.Children.Add(wp);
        if (items.Count == 0) _content.Children.Add(Muted(Loc.T(AppState.IsOnline ? "Common.Empty" : "Music.NoOfflineMusic")));
    }

    private void RenderSongs()
    {
        _content.Children.Clear();
        var cur = MusicPlayer.Current?.Id;
        for (var i = 0; i < _songs.Count; i++)
        {
            var idx = i;
            _content.Children.Add(MusicUi.TrackRow(_songs[i], (i + 1).ToString(), true, () => _ = MusicPlayer.PlayAsync(_songs, idx), _songs[i].Id == cur));
        }
        if (_songs.Count == 0) _content.Children.Add(Muted(Loc.T(AppState.IsOnline ? "Common.Empty" : "Music.NoOfflineMusic")));
    }

    protected override void OnMusicState()
    {
        if (_tab == "songs") RenderSongs();
    }

    private async Task ShuffleAllAsync()
    {
        try
        {
            List<BaseItem> songs = Online
                ? await AppState.Api!.GetMusicAsync(_view!.Id, "Audio", "Random", 300)
                : OfflineStore.AllDownloads().Where(d => d.FileAvailable && d.Item.Type == "Audio").Select(d => d.Item).ToList();
            await MusicPlayer.PlayAsync(songs, 0, shuffle: true);
        }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }
}

/// <summary>An album with its songs.</summary>
public sealed class AlbumPage : MusicPage
{
    private BaseItem _album;
    private List<BaseItem> _tracks = new();
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 18, 0, 0) };

    public AlbumPage(BaseItem album)
    {
        _album = album;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        Body.Children.Clear();
        try
        {
            if (AppState.IsOnline && AppState.Api != null)
            {
                _album = await AppState.Api.GetItemAsync(_album.Id);
                _tracks = await AppState.Api.GetAlbumTracksAsync(_album.Id);
            }
            else
            {
                if (OfflineStore.Data.Albums.TryGetValue(_album.Id, out var a)) _album = a.Item;
                _tracks = await MusicPlayer.TracksOfAsync(_album);
            }
        }
        catch (Exception ex) { Body.Children.Add(Muted(ex.Message)); return; }
        Items.Decorate(_album);
        Items.Decorate(_tracks);
        BuildHeader();
        Body.Children.Add(_list);
        RenderTracks();
    }

    private void BuildHeader()
    {
        var head = new DockPanel();
        var cover = MusicUi.Card(_album, 230);
        cover.IsHitTestVisible = false;
        ((StackPanel)cover.Content).Children.RemoveRange(1, ((StackPanel)cover.Content).Children.Count - 1);
        cover.Margin = new Thickness(0, 0, 26, 0);
        head.Children.Add(cover);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        info.Children.Add(new TextBlock { Text = Loc.T("Music.Album").ToUpperInvariant(), Style = MusicUi.S("Small") });
        info.Children.Add(H1(_album.Name));
        var artistName = _album.AlbumArtist ?? _album.AlbumArtists?.FirstOrDefault()?.Name ?? "";
        if (artistName.Length > 0)
        {
            var artistId = _album.AlbumArtists?.FirstOrDefault()?.Id;
            var link = new Button { Style = MusicUi.S("Ghost"), Content = artistName, Padding = new Thickness(0, 2, 0, 2), FontSize = 15, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Left };
            link.Click += (_, _) => Nav.Go(new ArtistPage(new BaseItem { Id = artistId ?? "offline:" + artistName, Type = "MusicArtist", Name = artistName }));
            info.Children.Add(link);
        }
        info.Children.Add(Muted(MusicUi.Meta(_album, _tracks)));
        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(MusicUi.TextButton(Loc.T("Details.Play"), () => _ = MusicPlayer.PlayAsync(_tracks), primary: true, glyph: "\uE768"));
        buttons.Children.Add(MusicUi.TextButton(Loc.T("Music.Shuffle"), () => _ = MusicPlayer.PlayAsync(_tracks, 0, shuffle: true), glyph: "\uE8B1"));
        if (AppState.IsOnline) buttons.Children.Add(MusicUi.TextButton(Loc.T("Music.Radio"), () => _ = MusicPlayer.PlayRadioAsync(_album), glyph: "\uE93E"));
        buttons.Children.Add(MusicUi.TextButton(Loc.T("Music.AddToQueue"), () => MusicPlayer.AddToQueue(_tracks), glyph: "\uE710"));
        var done = _tracks.Count(t => OfflineStore.Get(t.Id) != null);
        if (AppState.IsOnline && done < _tracks.Count)
            buttons.Children.Add(MusicUi.TextButton(Loc.T("Menu.Download"), async () => { await ItemActions.DownloadAsync(_album); await LoadAsync(); }, glyph: "\uE896"));
        else if (done > 0)
            buttons.Children.Add(MusicUi.TextButton(Loc.T("Music.Downloaded"), () => Nav.Go(new DownloadsPage()), glyph: "\uE73E"));
        var fav = _album.UserData?.IsFavorite == true;
        buttons.Children.Add(MusicUi.TextButton(fav ? Loc.T("Menu.Unfavorite") : Loc.T("Menu.Favorite"), async () => { await ItemActions.ToggleFavoriteAsync(_album); Body.Children.Clear(); BuildHeader(); Body.Children.Add(_list); }, glyph: fav ? "\uEB52" : "\uEB51"));
        info.Children.Add(buttons);
        head.Children.Add(info);
        Body.Children.Add(head);
    }

    private void RenderTracks()
    {
        _list.Children.Clear();
        var cur = MusicPlayer.Current?.Id;
        var discs = _tracks.Select(t => t.ParentIndexNumber ?? 1).Distinct().Count();
        int? disc = null;
        for (var i = 0; i < _tracks.Count; i++)
        {
            var t = _tracks[i];
            if (discs > 1 && t.ParentIndexNumber != disc)
            {
                disc = t.ParentIndexNumber;
                _list.Children.Add(new TextBlock { Text = string.Format(Loc.T("Music.Disc"), disc ?? 1), Style = MusicUi.S("Small"), Margin = new Thickness(8, 14, 0, 4) });
            }
            var idx = i;
            _list.Children.Add(MusicUi.TrackRow(t, (t.IndexNumber ?? i + 1).ToString(), false, () => _ = MusicPlayer.PlayAsync(_tracks, idx), t.Id == cur));
        }
        if (_tracks.Count == 0) _list.Children.Add(Muted(Loc.T("Common.Empty")));
    }

    protected override void OnMusicState() => RenderTracks();
}

/// <summary>An artist: albums and buttons for shuffle/radio.</summary>
public sealed class ArtistPage : MusicPage
{
    private BaseItem _artist;

    public ArtistPage(BaseItem artist)
    {
        _artist = artist;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        Body.Children.Clear();
        List<BaseItem> albums;
        var online = AppState.IsOnline && AppState.Api != null && !_artist.Id.StartsWith("offline:");
        try
        {
            if (online)
            {
                _artist = Items.Decorate(await AppState.Api!.GetItemAsync(_artist.Id));
                albums = Items.Decorate(await AppState.Api.GetArtistAlbumsAsync(_artist.Id));
            }
            else
            {
                albums = MusicUi.OfflineAlbums().Where(a => a.AlbumArtist == _artist.Name).ToList();
            }
        }
        catch (Exception ex) { Body.Children.Add(Muted(ex.Message)); return; }

        Body.Children.Add(new TextBlock { Text = Loc.T("Music.Artist").ToUpperInvariant(), Style = MusicUi.S("Small") });
        Body.Children.Add(H1(_artist.Name));
        if (!string.IsNullOrWhiteSpace(_artist.Overview)) Body.Children.Add(Muted(_artist.Overview!));
        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(MusicUi.TextButton(Loc.T("Music.ShuffleAll"), async () =>
        {
            var tracks = online ? await AppState.Api!.GetArtistTracksAsync(_artist.Id) : albums.SelectMany(a => MusicPlayer.TracksOfAsync(a).Result).ToList();
            await MusicPlayer.PlayAsync(tracks, 0, shuffle: true);
        }, primary: true, glyph: "\uE8B1"));
        if (online) buttons.Children.Add(MusicUi.TextButton(Loc.T("Music.Radio"), () => _ = MusicPlayer.PlayRadioAsync(_artist), glyph: "\uE93E"));
        Body.Children.Add(buttons);
        Body.Children.Add(H2(Loc.T("Music.Albums")));
        var wp = new WrapPanel { Margin = new Thickness(-8, 0, 0, 0) };
        foreach (var a in albums)
        {
            a.Subtitle = a.ProductionYear?.ToString() ?? "";
            wp.Children.Add(MusicUi.Card(a));
        }
        Body.Children.Add(wp);
        if (albums.Count == 0) Body.Children.Add(Muted(Loc.T("Common.Empty")));
    }
}

/// <summary>Big view of the playing song: queue, lyrics, equalizer.</summary>
public sealed class NowPlayingPage : Page
{
    private string _tab;
    private readonly Image _cover = new() { Width = 320, Height = 320, Stretch = Stretch.UniformToFill };
    private readonly TextBlock _title = new() { FontSize = 24, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 18, 0, 0) };
    private readonly TextBlock _artist = new() { FontSize = 15, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly Button _albumLink = new() { Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
    private readonly ContentControl _panel = new();
    private readonly StackPanel _lyrics = new();
    private readonly ScrollViewer _lyricsScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private int _lyricIdx = -2;
    private readonly DispatcherTimer _saveEq = new() { Interval = TimeSpan.FromSeconds(1) };

    public NowPlayingPage(string tab = "queue")
    {
        _tab = tab;
        Foreground = MusicUi.B("Fg");
        _albumLink.Style = MusicUi.S("Ghost");
        _artist.Foreground = MusicUi.B("Fg2");
        var root = new Grid { Margin = new Thickness(70, 26, 28, 20) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new StackPanel();
        left.Children.Add(new Border { Width = 320, Height = 320, CornerRadius = new CornerRadius(12), ClipToBounds = true, Background = MusicUi.B("Bg2"), Child = _cover, HorizontalAlignment = HorizontalAlignment.Left });
        left.Children.Add(_title);
        left.Children.Add(_artist);
        left.Children.Add(_albumLink);
        root.Children.Add(left);
        var right = new DockPanel();
        DockPanel.SetDock(_tabs, Dock.Top);
        right.Children.Add(_tabs);
        right.Children.Add(_panel);
        Grid.SetColumn(right, 1);
        root.Children.Add(right);
        Content = root;
        ItemContextMenu.Attach(root);
        _lyricsScroll.Content = _lyrics;
        _saveEq.Tick += (_, _) => { _saveEq.Stop(); AppState.SavePrefs(); };

        Loaded += (_, _) =>
        {
            MusicPlayer.StateChanged += Refresh;
            MusicPlayer.QueueChanged += RefreshPanel;
            MusicPlayer.LyricsChanged += RefreshLyrics;
            MusicPlayer.PositionChanged += OnPosition;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            MusicPlayer.StateChanged -= Refresh;
            MusicPlayer.QueueChanged -= RefreshPanel;
            MusicPlayer.LyricsChanged -= RefreshLyrics;
            MusicPlayer.PositionChanged -= OnPosition;
            if (_saveEq.IsEnabled) { _saveEq.Stop(); AppState.SavePrefs(); }
        };
    }

    private void Refresh()
    {
        var c = MusicPlayer.Current;
        if (c == null)
        {
            _title.Text = Loc.T("Music.NothingPlaying");
            _artist.Text = "";
            _albumLink.Visibility = Visibility.Collapsed;
            Img.SetUrl(_cover, null);
        }
        else
        {
            var d = Items.Decorate(c);
            Img.SetDecodeWidth(_cover, 480);
            Img.SetUrl(_cover, d.PosterUrl);
            _title.Text = c.Name;
            _artist.Text = string.Join(", ", c.Artists ?? new());
            _albumLink.Content = new TextBlock { Text = c.Album ?? "", Foreground = MusicUi.B("Fg3"), TextDecorations = TextDecorations.Underline };
            _albumLink.Visibility = c.AlbumId != null ? Visibility.Visible : Visibility.Collapsed;
            _albumLink.Click -= AlbumClick;
            _albumLink.Click += AlbumClick;
        }
        BuildTabs();
        RefreshPanel();
    }

    private void AlbumClick(object s, RoutedEventArgs e)
    {
        if (MusicPlayer.Current is { PodcastFeed: { } feed }) Nav.Go(new PodcastPage(feed));
        else if (MusicPlayer.Current is { AlbumId: { } id } c) Nav.Go(new AlbumPage(new BaseItem { Id = id, Type = "MusicAlbum", Name = c.Album ?? "" }));
    }

    private void BuildTabs()
    {
        _tabs.Children.Clear();
        foreach (var (key, text) in new[] { ("queue", "Music.Queue"), ("lyrics", "Music.Lyrics"), ("eq", "Music.Equalizer") })
        {
            var active = key == _tab;
            var b = new Button
            {
                Style = MusicUi.S("Ghost"), Content = Loc.T(text), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 6, 0),
                Foreground = active ? MusicUi.B("Fg") : MusicUi.B("Fg2"), FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                BorderBrush = MusicUi.B("Accent"), BorderThickness = new Thickness(0, 0, 0, active ? 2 : 0),
            };
            b.Click += (_, _) => { _tab = key; BuildTabs(); RefreshPanel(); };
            _tabs.Children.Add(b);
        }
    }

    private void RefreshPanel()
    {
        switch (_tab)
        {
            case "lyrics": _panel.Content = _lyricsScroll; RefreshLyrics(); break;
            case "eq": _panel.Content = BuildEq(); break;
            default: _panel.Content = BuildQueue(); break;
        }
    }

    // ---------------------------------------------------------------- queue

    private UIElement BuildQueue()
    {
        var list = new StackPanel();
        var q = MusicPlayer.Queue;
        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(MusicUi.TextButton(MusicPlayer.Shuffle ? Loc.T("Music.ShuffleOff") : Loc.T("Music.Shuffle"), MusicPlayer.ToggleShuffle, glyph: "\uE8B1"));
        bar.Children.Add(MusicUi.TextButton(Loc.T("Music.ClearUpcoming"), MusicPlayer.ClearUpcoming, glyph: "\uE74D"));
        list.Children.Add(bar);
        if (MusicPlayer.Current is { } cur)
        {
            list.Children.Add(new TextBlock { Text = Loc.T("Music.NowPlaying"), Style = MusicUi.S("Small"), Margin = new Thickness(8, 6, 0, 4) });
            list.Children.Add(QueueRow(cur, MusicPlayer.Index, true));
        }
        if (MusicPlayer.Index < q.Count - 1)
            list.Children.Add(new TextBlock { Text = Loc.T("Music.UpNext") + (MusicPlayer.Radio ? " · " + Loc.T("Music.RadioOn") : ""), Style = MusicUi.S("Small"), Margin = new Thickness(8, 14, 0, 4) });
        for (var i = MusicPlayer.Index + 1; i < q.Count && i < MusicPlayer.Index + 200; i++) list.Children.Add(QueueRow(q[i], i, false));
        if (q.Count == 0) list.Children.Add(new TextBlock { Text = Loc.T("Music.EmptyQueue"), Style = MusicUi.S("Muted") });
        return new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private UIElement QueueRow(BaseItem t, int index, bool current)
    {
        var row = new DockPanel();
        if (!current)
        {
            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            tools.Children.Add(MusicUi.IconButton("\uE70E", Loc.T("Music.MoveUp"), () => MusicPlayer.Move(index, index - 1), 12));
            tools.Children.Add(MusicUi.IconButton("\uE70D", Loc.T("Music.MoveDown"), () => MusicPlayer.Move(index, index + 1), 12));
            tools.Children.Add(MusicUi.IconButton("\uE711", Loc.T("Music.Remove"), () => MusicPlayer.Remove(index), 12));
            DockPanel.SetDock(tools, Dock.Right);
            row.Children.Add(tools);
        }
        row.Children.Add(MusicUi.TrackRow(t, (index + 1).ToString(), false, () => MusicPlayer.Jump(index), current));
        return row;
    }

    // ---------------------------------------------------------------- lyrics

    private void RefreshLyrics()
    {
        if (_tab != "lyrics") return;
        _lyrics.Children.Clear();
        _lyricIdx = -2;
        var lines = MusicPlayer.Lyrics;
        if (lines.Count == 0)
        {
            _lyrics.Children.Add(new TextBlock { Text = Loc.T(MusicPlayer.IsActive ? "Music.NoLyrics" : "Music.NothingPlaying"), Style = MusicUi.S("Muted"), Margin = new Thickness(8) });
            return;
        }
        foreach (var l in lines)
        {
            var tb = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(l.Text) ? "♪" : l.Text, FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(8, 6, 8, 6), Foreground = MusicUi.B(lines.Any(x => x.Start != null) ? "Fg3" : "Fg"), Tag = l, Cursor = l.Start != null ? Cursors.Hand : null,
            };
            if (l.Start is long st) tb.MouseLeftButtonUp += (_, _) => MusicPlayer.Seek(st / (double)TimeSpan.TicksPerSecond);
            _lyrics.Children.Add(tb);
        }
        OnPosition();
    }

    private void OnPosition()
    {
        if (_tab != "lyrics" || MusicPlayer.Lyrics.Count == 0 || MusicPlayer.Lyrics.All(l => l.Start == null)) return;
        var idx = MusicPlayer.LyricIndex();
        if (idx == _lyricIdx) return;
        _lyricIdx = idx;
        for (var i = 0; i < _lyrics.Children.Count; i++)
            if (_lyrics.Children[i] is TextBlock tb) tb.Foreground = MusicUi.B(i == idx ? "Fg" : i < idx ? "Fg2" : "Fg3");
        if (idx >= 0 && idx < _lyrics.Children.Count && _lyrics.Children[idx] is FrameworkElement fe)
        {
            // keep the active line in the upper third
            var p = fe.TransformToAncestor(_lyrics).Transform(new Point(0, 0));
            _lyricsScroll.ScrollToVerticalOffset(Math.Max(0, p.Y - _lyricsScroll.ViewportHeight / 3));
        }
    }

    // ---------------------------------------------------------------- equalizer

    private UIElement BuildEq()
    {
        var p = AppState.Prefs;
        if (p.EqBands.Length != MusicPlayer.EqFreqs.Length) p.EqBands = new double[MusicPlayer.EqFreqs.Length];
        var root = new StackPanel();
        var on = new CheckBox { Content = Loc.T("Music.EqOn"), IsChecked = p.EqEnabled, Margin = new Thickness(0, 0, 0, 12) };
        on.Click += (_, _) => { p.EqEnabled = on.IsChecked == true; MusicPlayer.ApplyEqualizer(); _saveEq.Stop(); _saveEq.Start(); };
        root.Children.Add(on);
        var presets = new WrapPanel { Margin = new Thickness(0, 0, 0, 16) };
        var sliders = new List<Slider>();
        foreach (var (key, bands) in MusicPlayer.EqPresets)
        {
            var preset = bands;
            var b = new Button { Content = Loc.T(key), Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(12, 5, 12, 5) };
            b.Click += (_, _) =>
            {
                for (var i = 0; i < sliders.Count; i++) sliders[i].Value = preset[i];
                p.EqEnabled = true;
                on.IsChecked = true;
                MusicPlayer.ApplyEqualizer();
            };
            presets.Children.Add(b);
        }
        root.Children.Add(presets);
        var grid = new UniformGrid { Rows = 1, Columns = MusicPlayer.EqFreqs.Length, HorizontalAlignment = HorizontalAlignment.Left };
        for (var i = 0; i < MusicPlayer.EqFreqs.Length; i++)
        {
            var band = i;
            var col = new StackPanel { Margin = new Thickness(6, 0, 6, 0), Width = 44 };
            var val = new TextBlock { Text = Db(p.EqBands[i]), Style = MusicUi.S("Small"), HorizontalAlignment = HorizontalAlignment.Center };
            var s = new Slider
            {
                Orientation = Orientation.Vertical, Minimum = -12, Maximum = 12, Value = p.EqBands[i], Height = 200, TickFrequency = 1,
                IsSnapToTickEnabled = true, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 6),
                ToolTip = Loc.T("Music.EqHint"),
            };
            s.ValueChanged += (_, e) =>
            {
                p.EqBands[band] = e.NewValue;
                val.Text = Db(e.NewValue);
                MusicPlayer.ApplyEqualizer();
                _saveEq.Stop();
                _saveEq.Start();
            };
            s.MouseDoubleClick += (_, _) => s.Value = 0;
            sliders.Add(s);
            col.Children.Add(val);
            col.Children.Add(s);
            var f = MusicPlayer.EqFreqs[i];
            col.Children.Add(new TextBlock { Text = f >= 1000 ? $"{f / 1000}k" : f.ToString(), Style = MusicUi.S("Small"), HorizontalAlignment = HorizontalAlignment.Center });
            grid.Children.Add(col);
        }
        root.Children.Add(grid);
        root.Children.Add(new TextBlock { Text = Loc.T("Music.EqHint"), Style = MusicUi.S("Small"), Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap });
        return root;
    }

    private static string Db(double v) => (v > 0 ? "+" : "") + v.ToString("0") + " dB";
}
