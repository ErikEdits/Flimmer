using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Flimmer.Core;

namespace Flimmer.Views;

public partial class DetailsPage : Page
{
    public sealed record PersonVm(string Id, string Name, string? Role, string? ImageUrl);
    public sealed record ChapterVm(string Name, string Time, long Ticks, string? ImageUrl);

    private BaseItem _item;
    private BaseItem? _playTarget;      // what "Play" starts (next up episode for series)
    private List<BaseItem> _seasons = new();
    private BaseItem? _season;
    private List<FlimmerTrailer> _trailers = new();
    private bool _loaded;

    public DetailsPage(BaseItem item)
    {
        InitializeComponent();
        _item = item;
        TitleText.Text = item.Name;
        ItemContextMenu.Attach(EpisodeList);
        ItemContextMenu.Attach(SimilarList);
        Loaded += async (_, _) =>
        {
            if (_loaded) { RefreshState(); return; }
            _loaded = true;
            await LoadAsync();
        };
    }

    private async Task LoadAsync()
    {
        var api = AppState.Api;
        try
        {
            if (AppState.IsOnline && api != null)
                _item = Items.Decorate(await api.GetItemAsync(_item.Id));
            else
                _item = Items.Decorate(OfflineStore.Get(_item.Id)?.Item ?? (OfflineStore.Data.Series.TryGetValue(_item.Id, out var s) ? s.Item : _item));
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
            return;
        }
        Fill();
        if (_item.IsSeries || _item.Type == "Season") await LoadSeasonsAsync();
        else if (_item.Type == "BoxSet") await LoadBoxSetAsync();
        else _playTarget = _item;
        RefreshState();
        if (AppState.IsOnline && api != null) _ = LoadExtrasAsync();
    }

    private void Fill()
    {
        var i = _item;
        Img.SetUrl(Backdrop, i.BackdropUrl);
        Img.SetUrl(Poster, i.IsEpisode ? i.PosterUrl : i.PosterUrl);
        if (i.IsEpisode)
        {
            PosterBox.Width = 380;
            Poster.Height = 214;
            Img.SetUrl(Poster, i.ThumbUrl);
        }
        TitleText.Text = i.IsEpisode ? i.Name : i.Name;
        Breadcrumb.Text = i.Type switch
        {
            "Episode" => $"{i.SeriesName}  ›  {i.SeasonName}  ›  {Loc.T("Common.Episode")} {i.IndexNumber}",
            "Season" => $"{i.SeriesName}  ›  {i.Name}",
            _ => "",
        };
        Breadcrumb.Visibility = Breadcrumb.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        OriginalTitle.Text = i.OriginalTitle != null && i.OriginalTitle != i.Name ? i.OriginalTitle : "";
        OriginalTitle.Visibility = OriginalTitle.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        MetaRow.Children.Clear();
        void Meta(string? text, Brush? fg = null)
        {
            if (string.IsNullOrEmpty(text)) return;
            MetaRow.Children.Add(new Border
            {
                Background = (Brush)FindResource("Bg3"), CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0, 0, 8, 6),
                Child = new TextBlock { Text = text, FontSize = 13, Foreground = fg ?? (Brush)FindResource("Fg2") },
            });
        }
        Meta(i.IsSeries ? i.Subtitle : i.ProductionYear?.ToString());
        Meta(i.OfficialRating);
        Meta(i.RuntimeText);
        if (i.CommunityRating is double cr) Meta($"★ {cr:0.0}", (Brush)FindResource("Warning"));
        if (i.CriticRating is double crit) Meta($"🍅 {crit:0}%");
        if (i.ProviderIds.TryGetValue("Imdb", out var imdb)) Meta("IMDb");
        if (i.IsSeries && i.Status != null) Meta(i.Status == "Continuing" ? Loc.T("Details.Continuing") : Loc.T("Details.Ended"));
        if (i.IsEpisode && i.PremiereDate is DateTime pd) Meta(pd.ToLocalTime().ToString("d"));

        GenreRow.Children.Clear();
        foreach (var g in i.Genres)
        {
            var b = new Button { Content = g, Style = (Style)FindResource("Ghost"), Padding = new Thickness(8, 2, 8, 2), FontSize = 13, Foreground = (Brush)FindResource("Accent") };
            var genre = g;
            b.Click += async (_, _) =>
            {
                if (AppState.Api == null || !AppState.IsOnline) return;
                try
                {
                    var res = await AppState.Api.GetAsync<BaseItem>($"/Genres/{Uri.EscapeDataString(genre)}?userId={AppState.Api.UserId}");
                    res.Type = "Genre";
                    Nav.Open(res);
                }
                catch (Exception ex) { Dialogs.Error(ex.Message); }
            };
            GenreRow.Children.Add(b);
        }
        Tagline.Text = i.Taglines.FirstOrDefault() ?? "";
        Tagline.Visibility = Tagline.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Overview.Text = i.Overview ?? "";

        EditButton.Visibility = AppState.IsAdmin && AppState.IsOnline ? Visibility.Visible : Visibility.Collapsed;
        DownloadButton.IsEnabled = AppState.IsOnline || OfflineStore.Get(i.Id) != null;
        FillMediaInfo(i.MediaSources.FirstOrDefault());
        if (i.MediaSources.Count > 1)
        {
            VersionRow.Visibility = Visibility.Visible;
            VersionBox.ItemsSource = i.MediaSources.Select(m => new ComboBoxItem { Content = m.Name ?? m.Container, Tag = m }).ToList();
            VersionBox.SelectedIndex = 0;
        }

        // Chapters
        var src = i.MediaSources.FirstOrDefault();
        if (i.Chapters.Count > 1 && AppState.Api != null)
        {
            ChaptersPanel.Visibility = Visibility.Visible;
            ChapterList.ItemsSource = i.Chapters.Select((c, n) => new ChapterVm(
                c.Name ?? $"{Loc.T("Details.Chapter")} {n + 1}",
                TimeSpan.FromTicks(c.StartPositionTicks).ToString(@"h\:mm\:ss"),
                c.StartPositionTicks,
                c.ImageTag != null && AppState.IsOnline ? $"{AppState.Api.BaseUrl}/Items/{i.Id}/Images/Chapter/{n}?tag={c.ImageTag}&fillWidth=400&quality=85" : null)).ToList();
        }

        // Cast
        if (i.People.Count > 0 && AppState.Api != null)
        {
            CastPanel.Visibility = Visibility.Visible;
            CastList.ItemsSource = i.People.Take(40).Select(p => new PersonVm(p.Id, p.Name, p.Role ?? TranslateType(p.Type),
                p.PrimaryImageTag != null && AppState.IsOnline ? $"{AppState.Api.BaseUrl}/Items/{p.Id}/Images/Primary?fillHeight=200&quality=85&tag={p.PrimaryImageTag}" : null)).ToList();
        }
    }

    private static string? TranslateType(string? t) => t switch
    {
        "Director" => Loc.T("Person.Director"),
        "Writer" => Loc.T("Person.Writer"),
        "Producer" => Loc.T("Person.Producer"),
        _ => t,
    };

    private void FillMediaInfo(MediaSource? src)
    {
        if (src == null) { MediaInfoPanel.Visibility = Visibility.Collapsed; return; }
        MediaInfoPanel.Visibility = Visibility.Visible;
        var audio = src.MediaStreams.Where(s => s.Type == "Audio").Select(s => s.DisplayTitle ?? s.Language).ToList();
        var subs = src.MediaStreams.Where(s => s.Type == "Subtitle").Select(s => s.DisplayTitle ?? s.Language).ToList();
        AudioInfo.Text = audio.Count > 0 ? Loc.T("Details.Audio") + ": " + string.Join(" · ", audio) : "";
        SubInfo.Text = subs.Count > 0 ? Loc.T("Details.Subtitles") + ": " + string.Join(" · ", subs) : "";
        var v = src.MediaStreams.FirstOrDefault(s => s.Type == "Video");
        var lines = new List<string>
        {
            $"{Loc.T("Tech.Container")}: {src.Container}   {Loc.T("Tech.Size")}: {(src.Size is long sz ? $"{sz / 1024.0 / 1024 / 1024:0.00} GB" : "?")}   {Loc.T("Tech.Bitrate")}: {(src.Bitrate is long br ? $"{br / 1_000_000.0:0.0} Mbit/s" : "?")}",
        };
        if (v != null) lines.Add($"Video: {v.Codec?.ToUpperInvariant()} {v.Profile} {v.Width}x{v.Height} {v.VideoRangeType ?? v.VideoRange}");
        foreach (var a in src.MediaStreams.Where(s => s.Type == "Audio"))
            lines.Add($"Audio: {a.Codec?.ToUpperInvariant()} {a.ChannelLayout ?? a.Channels + "ch"} {a.Language} {(a.IsDefault ? "(Standard)" : "")}");
        foreach (var s in src.MediaStreams.Where(s => s.Type == "Subtitle"))
            lines.Add($"{Loc.T("Details.Subtitles")}: {s.Codec?.ToUpperInvariant()} {s.Language} {(s.IsForced ? "forced" : "")} {(s.IsExternal ? "extern" : "")}");
        if (AppState.IsAdmin && src.Path != null) lines.Add($"{Loc.T("Tech.Path")}: {src.Path}");
        TechInfo.Text = string.Join("\n", lines);
    }

    private void Version_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (VersionBox.SelectedItem is ComboBoxItem { Tag: MediaSource m }) FillMediaInfo(m);
    }

    // ------------------------------------------------------------ series / seasons / boxsets

    private async Task LoadSeasonsAsync()
    {
        SeriesPanel.Visibility = Visibility.Visible;
        ChaptersPanel.Visibility = Visibility.Collapsed;
        var seriesId = _item.IsSeries ? _item.Id : _item.SeriesId ?? _item.ParentId!;
        if (AppState.IsOnline && AppState.Api != null)
        {
            try
            {
                _seasons = Items.Decorate(await AppState.Api.GetSeasonsAsync(seriesId));
                var next = (await AppState.Api.GetNextUpAsync(1, seriesId)).FirstOrDefault();
                var resume = (await AppState.Api.GetItemsAsync($"parentId={seriesId}&recursive=true&includeItemTypes=Episode&filters=IsResumable&sortBy=DatePlayed&sortOrder=Descending&limit=1&fields={JellyfinApi.DefaultFields}")).Items.FirstOrDefault();
                _playTarget = resume ?? next;
                if (_playTarget == null)
                {
                    var all = await AppState.Api.GetEpisodesAsync(seriesId);
                    _playTarget = all.FirstOrDefault();
                }
                if (_playTarget != null) Items.Decorate(_playTarget);
            }
            catch (Exception ex) { ErrorText.Text = ex.Message; }
        }
        else
        {
            // offline: seasons from downloaded episodes
            var eps = OfflineStore.AllDownloads().Where(d => d.Item.SeriesId == seriesId && d.FileAvailable).Select(d => Items.Decorate(d.Item)).ToList();
            _seasons = eps.GroupBy(e => e.SeasonId ?? "").Select(g => new BaseItem
            {
                Id = g.Key, Type = "Season", Name = g.First().SeasonName ?? $"{Loc.T("Common.Season")} {g.First().ParentIndexNumber}",
                IndexNumber = g.First().ParentIndexNumber, SeriesId = seriesId,
            }).OrderBy(s => s.IndexNumber).ToList();
            _playTarget = eps.OrderBy(e => e.ParentIndexNumber).ThenBy(e => e.IndexNumber).FirstOrDefault(e => !e.IsPlayed);
        }
        SeasonTabs.ItemsSource = _seasons;
        var start = _item.Type == "Season" ? _seasons.FirstOrDefault(s => s.Id == _item.Id)
                    : _seasons.FirstOrDefault(s => s.Id == _playTarget?.SeasonId) ?? _seasons.FirstOrDefault(s => s.IndexNumber > 0) ?? _seasons.FirstOrDefault();
        if (start != null) await ShowSeasonAsync(start);
    }

    private async void Season_Click(object sender, RoutedEventArgs e) => await ShowSeasonAsync((BaseItem)((FrameworkElement)sender).Tag);

    private async Task ShowSeasonAsync(BaseItem season)
    {
        _season = season;
        Dispatcher.BeginInvoke(() =>
        {
            foreach (var rb in FindChildren<RadioButton>(SeasonTabs)) rb.IsChecked = (rb.Tag as BaseItem)?.Id == season.Id;
        }, System.Windows.Threading.DispatcherPriority.Loaded);
        var seriesId = _item.IsSeries ? _item.Id : _item.SeriesId ?? _item.ParentId!;
        List<BaseItem> eps;
        if (AppState.IsOnline && AppState.Api != null)
        {
            try { eps = Items.Decorate(await AppState.Api.GetEpisodesAsync(seriesId, season.Id)); }
            catch (Exception ex) { ErrorText.Text = ex.Message; return; }
        }
        else
        {
            eps = OfflineStore.AllDownloads().Where(d => d.Item.SeriesId == seriesId && (d.Item.SeasonId ?? "") == season.Id && d.FileAvailable)
                .Select(d => Items.Decorate(d.Item)).OrderBy(e => e.IndexNumber).ToList();
        }
        EpisodeList.ItemsSource = eps;
        SeasonDownload.IsEnabled = AppState.IsOnline;
    }

    private async Task LoadBoxSetAsync()
    {
        if (AppState.Api == null || !AppState.IsOnline) return;
        var res = await AppState.Api.GetItemsAsync($"parentId={_item.Id}&fields={JellyfinApi.DefaultFields}&sortBy=PremiereDate,ProductionYear,SortName");
        SimilarPanel.Visibility = Visibility.Visible;
        ((TextBlock)SimilarPanel.Children[0]).Text = Loc.T("Details.InCollection");
        SimilarList.ItemsSource = Items.Decorate(res.Items);
        _playTarget = res.Items.FirstOrDefault(x => !x.IsPlayed) ?? res.Items.FirstOrDefault();
    }

    private static IEnumerable<T> FindChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (var n = 0; n < VisualTreeHelper.GetChildrenCount(root); n++)
        {
            var c = VisualTreeHelper.GetChild(root, n);
            if (c is T t) yield return t;
            foreach (var x in FindChildren<T>(c)) yield return x;
        }
    }

    // ------------------------------------------------------------ extras (similar, trailers)

    private async Task LoadExtrasAsync()
    {
        var api = AppState.Api!;
        if (_item.Type is "Movie" or "Series")
        {
            try
            {
                var sim = Items.Decorate(await api.GetSimilarAsync(_item.Id));
                if (sim.Count > 0)
                {
                    SimilarPanel.Visibility = Visibility.Visible;
                    SimilarList.ItemsSource = sim;
                }
            }
            catch { }
        }
        try
        {
            if (AppState.HasPlugin("trailers"))
                _trailers = (await api.GetTrailersAsync(_item.Id)).Where(t => t.Official).ToList();
            if (_trailers.Count == 0 && _item.RemoteTrailers is { Count: > 0 } rt)
                _trailers = rt.Where(r => r.Url != null).Select(r => new FlimmerTrailer { Name = r.Name ?? "Trailer", Url = r.Url!, Site = "YouTube" }).ToList();
        }
        catch { }
        TrailerButton.Visibility = _trailers.Count > 0 && !_item.IsEpisode ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------ state + actions

    private void RefreshState()
    {
        var target = _playTarget ?? _item;
        var dl = OfflineStore.Get(_item.Id);
        var resume = target.HasProgress && target.UserData != null;
        PlayText.Text = _item.IsSeries || _item.Type == "Season"
            ? (target.IsEpisode ? $"{(resume ? Loc.T("Details.Resume") : Loc.T("Details.Play"))} {target.EpisodeLabel}" : Loc.T("Details.Play"))
            : resume ? $"{Loc.T("Details.Resume")} {TimeSpan.FromTicks(target.UserData!.PlaybackPositionTicks):h\\:mm\\:ss}" : Loc.T("Details.Play");
        PlayButton.IsEnabled = target.IsPlayable && (AppState.IsOnline || OfflineStore.Playable(target.Id) != null);
        FromStartButton.Visibility = resume ? Visibility.Visible : Visibility.Collapsed;

        var fav = _item.UserData?.IsFavorite == true;
        FavButton.Foreground = fav ? (Brush)FindResource("Danger") : (Brush)FindResource("Fg");
        FavButton.Content = fav ? "\uEB52" : "\uEB51";
        PlayedButton.Foreground = _item.IsPlayed ? (Brush)FindResource("Accent") : (Brush)FindResource("Fg");
        PlayedButton.ToolTip = _item.IsPlayed ? Loc.T("Menu.MarkUnplayed") : Loc.T("Menu.MarkPlayed");

        if (target.RunTimeTicks is long rt && target.IsPlayable)
        {
            var left = rt - (resume ? target.UserData!.PlaybackPositionTicks : 0);
            EndsAt.Text = string.Format(Loc.T("Details.EndsAt"), DateTime.Now.AddTicks(left).ToString("HH:mm"));
        }
        else EndsAt.Text = "";

        DownloadStateText.Text = dl switch
        {
            null => "",
            { State: DownloadState.Done } => Loc.T("Details.Downloaded"),
            { State: DownloadState.Downloading } d => $"{Loc.T("Dl.Downloading")} {d.Percent:0}%",
            { State: DownloadState.Failed } d => Loc.T("Dl.Failed") + ": " + d.Error,
            _ => Loc.T("Dl.Queued"),
        };
        DownloadButton.Content = dl == null ? "\uE896" : "\uE74D";
        DownloadButton.ToolTip = dl == null ? Loc.T("Menu.Download") : Loc.T("Menu.RemoveDownload");
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        var t = _playTarget ?? _item;
        if (VersionBox.SelectedItem is ComboBoxItem { Tag: MediaSource m } && t == _item) Player.PlayerLauncher.PreferredMediaSourceId = m.Id;
        Nav.Play(t);
    }

    private void FromStart_Click(object sender, RoutedEventArgs e) => Nav.Play(_playTarget ?? _item, fromStart: true);

    private void Trailer_Click(object sender, RoutedEventArgs e)
    {
        if (_trailers.Count == 0) return;
        TrailerWindow.Open(Window.GetWindow(this)!, _trailers, _item.Name);
    }

    private async void Fav_Click(object sender, RoutedEventArgs e)
    {
        try { await ItemActions.ToggleFavoriteAsync(_item); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
        RefreshState();
    }

    private async void Played_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ItemActions.TogglePlayedAsync(_item);
            if (_item.IsSeries && _season != null) await ShowSeasonAsync(_season);
        }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
        RefreshState();
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (OfflineStore.Get(_item.Id) != null)
        {
            if (Dialogs.Confirm(Loc.T("Dl.RemoveConfirm"))) DownloadManager.Remove(_item.Id);
        }
        else
        {
            try { await ItemActions.DownloadAsync(_item); }
            catch (Exception ex) { Dialogs.Error(ex.Message); }
        }
        RefreshState();
        if (_season != null) await ShowSeasonAsync(_season);
    }

    private async void SeasonDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_season == null) return;
        try { await ItemActions.DownloadAsync(_season); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }

    private async void EpisodePlayed_Click(object sender, RoutedEventArgs e)
    {
        var ep = (BaseItem)((FrameworkElement)sender).Tag;
        try { await ItemActions.TogglePlayedAsync(ep); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
        EpisodeList.Items.Refresh();
    }

    private void EpisodeMenu_Click(object sender, RoutedEventArgs e)
    {
        var fe = (FrameworkElement)sender;
        var menu = ItemContextMenu.Build((BaseItem)fe.Tag, () => EpisodeList.Items.Refresh());
        menu.PlacementTarget = fe;
        menu.IsOpen = true;
    }

    private void Person_Click(object sender, RoutedEventArgs e)
    {
        var p = (PersonVm)((FrameworkElement)sender).Tag;
        if (!AppState.IsOnline) return;
        Nav.Open(new BaseItem { Id = p.Id, Name = p.Name, Type = "Person" });
    }

    private void Chapter_Click(object sender, RoutedEventArgs e)
    {
        var c = (ChapterVm)((FrameworkElement)sender).Tag;
        _ = Player.PlayerLauncher.PlayAsync(_item, startTicks: c.Ticks);
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (AppState.Api == null) return;
        Process.Start(new ProcessStartInfo($"{AppState.Api.BaseUrl}/web/#/details?id={_item.Id}&serverId={AppState.Server?.Id}") { UseShellExecute = true });
    }
}
