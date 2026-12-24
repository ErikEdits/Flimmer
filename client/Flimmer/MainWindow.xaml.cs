using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Flimmer.Core;
using Flimmer.Views;

namespace Flimmer;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Nav.Frame = ContentFrame;
        MusicBarHost.Content = new NowPlayingBar();
        SourceInitialized += (_, _) => MediaControls.Init(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        Width = AppState.Device.WindowWidth;
        Height = AppState.Device.WindowHeight;
        if (AppState.Device.WindowMaximized) WindowState = WindowState.Maximized;

        ContentFrame.Navigated += (_, _) =>
        {
            BackButton.Visibility = ContentFrame.CanGoBack && ContentFrame.Content is not HomePage ? Visibility.Visible : Visibility.Collapsed;
            SyncNavSelection();
        };
        AppState.OnlineChanged += OnOnlineChanged;
        AppState.SessionChanged += () => Dispatcher.Invoke(OnSessionChanged);
        OfflineStore.Changed += () => Dispatcher.BeginInvoke(UpdateSyncText);
        DownloadManager.Progress += _ => Dispatcher.BeginInvoke(UpdateDownloadBadge);
        DownloadManager.Completed += e => Dispatcher.BeginInvoke(() =>
        {
            if (AppState.Device.NotifyDownloadDone)
                App.Tray?.Notify(Loc.T("Dl.DoneTitle"), e.Item.IsEpisode ? $"{e.Item.SeriesName} {e.Item.EpisodeLabel} · {e.Item.Name}" : e.Item.Name);
        });
        SyncService.AskConflict = c => Dispatcher.Invoke(() => Task.FromResult(ConflictDialog.Ask(this, c)));
        SyncService.Synced += n => Dispatcher.BeginInvoke(() => App.Tray?.Notify(Loc.T("Sync.DoneTitle"), string.Format(Loc.T("Sync.DoneText"), n)));

        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.XButton1) { Nav.Back(); e.Handled = true; }
            if (e.ChangedButton == MouseButton.XButton2 && ContentFrame.CanGoForward) { ContentFrame.GoForward(); e.Handled = true; }
        };
        PreviewKeyDown += (_, e) =>
        {
            // full-size player: keys go to the player even if the main window has the focus
            if (Player.PlayerLauncher.Current is { IsMini: false } pv && PlayerLayer.Visibility == Visibility.Visible)
            {
                pv.OnKey(e);
                return;
            }
            if (PlayerLayer.Visibility == Visibility.Visible && PlayerLayer.Children.Count > 0 && PlayerLayer.Children[0] is TrailerView tv && e.Key == Key.Escape)
            {
                tv.Close();
                e.Handled = true;
                return;
            }
            // space pauses music when no text box has the focus
            if (e.Key == Key.Space && Player.MusicPlayer.IsActive && PlayerLayer.Visibility != Visibility.Visible
                && e.OriginalSource is not TextBox and not PasswordBox and not ButtonBase)
            {
                Player.MusicPlayer.TogglePause();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.BrowserBack || (e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt) || (e.Key == Key.Back && e.OriginalSource is not TextBox))
            {
                Nav.Back();
                e.Handled = true;
            }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                NavSearch.IsChecked = true;
                Nav.Go(new SearchPage());
                e.Handled = true;
            }
            else if (e.Key == Key.F11)
            {
                ToggleTvMode();
                e.Handled = true;
            }
        };
        Loaded += async (_, _) => await StartAsync();
        ApplyTvMode();
    }

    private async Task StartAsync()
    {
        // Auto login with the last used profile, else show the profile/login screen.
        var server = AppState.Device.LastServerId is { } sid ? AppState.Store.Find(sid) : null;
        var user = server?.Users.FirstOrDefault(u => u.Id == AppState.Device.LastUserId);
        if (server != null && user != null && user.PinHash == null)
        {
            ShowOverlay(new LoadingPage(Loc.T("Login.Connecting")));
            var conn = await AppState.ConnectAsync(server);
            try
            {
                await AppState.ActivateAsync(server, user, conn?.api);
                return;
            }
            catch (Exception ex)
            {
                Log.Warn("auto login: " + ex.Message);
            }
        }
        ShowProfiles();
    }

    public void ShowProfiles() => ShowOverlay(AppState.Store.Servers.Any(s => s.Users.Count > 0) ? new ProfilesPage() : new ConnectPage());

    public void ShowOverlay(Page page)
    {
        OverlayFrame.Navigate(page);
        OverlayFrame.Visibility = Visibility.Visible;
    }

    public void HideOverlay()
    {
        OverlayFrame.Visibility = Visibility.Collapsed;
        OverlayFrame.Content = null;
    }

    private async void OnSessionChanged()
    {
        if (AppState.User == null || AppState.Server == null)
        {
            DownloadManager.Stop();
            ShowProfiles();
            return;
        }
        HideOverlay();
        OfflineStore.Load(AppState.Server.Id, AppState.User.Id);
        UserName.Text = AppState.User.Name;
        UserInitial.Text = AppState.User.Name.Length > 0 ? AppState.User.Name[..1].ToUpperInvariant() : "?";
        ServerName.Text = AppState.Server.Name;
        UserImage.Source = null;
        if (AppState.User.ImageTag != null && AppState.Api != null)
            UserImage.Source = await ImageCache.GetAsync(AppState.Api.UserImageUrl(AppState.User.Id, AppState.User.ImageTag), 80);
        NavAdmin.Visibility = AppState.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
        while (ContentFrame.CanGoBack) ContentFrame.RemoveBackEntry();
        OnOnlineChanged(AppState.IsOnline);
        DownloadManager.Start();
        NavHome.IsChecked = true;
        Nav.Go(new HomePage());
        if (AppState.IsOnline) _ = AfterOnlineAsync();
        await OpenDebugPageAsync();
    }

    /// <summary>Test hook (only with FLIMMER_HOME set): FLIMMER_DEBUG_PAGE = search | downloads | settings | calendar | stats | admin | details:Name | play:Name</summary>
    private static async Task OpenDebugPageAsync()
    {
        var page = Environment.GetEnvironmentVariable("FLIMMER_DEBUG_PAGE");
        if (string.IsNullOrEmpty(page) || Environment.GetEnvironmentVariable("FLIMMER_HOME") == null) return;
        try
        {
            var arg = page.Contains(':') ? page[(page.IndexOf(':') + 1)..] : "";
            BaseItem? Find(IEnumerable<BaseItem> list) => list.FirstOrDefault(i => i.Name.Contains(arg, StringComparison.OrdinalIgnoreCase));
            async Task<BaseItem?> FindAsync()
            {
                if (AppState.IsOnline && AppState.Api != null) return Find(await AppState.Api.SearchAsync(arg));
                return Find(OfflineStore.AllDownloads().Select(d => d.Item));
            }
            switch (page.Split(':')[0])
            {
                case "search": Nav.Go(new SearchPage()); break;
                case "downloads": Nav.Go(new DownloadsPage()); break;
                case "settings": Nav.Go(new SettingsPage()); break;
                case "calendar": Nav.Go(new CalendarPage()); break;
                case "stats": Nav.Go(new StatsPage()); break;
                case "admin": Nav.Go(new AdminPage()); break;
                case "details": if (await FindAsync() is { } d) Nav.Open(d); break;
                case "play": if (await FindAsync() is { } p) await Player.PlayerLauncher.PlayAsync(p); break;
                case "music":
                    if (AppState.Api != null && (await AppState.Api.GetViewsAsync()).FirstOrDefault(v => v.CollectionType == "music") is { } mv) Nav.Go(new MusicLibraryPage(mv));
                    else Nav.Go(new MusicLibraryPage(null));
                    break;
                case "playmusic": // playmusic:Album → plays the album and opens it
                    if (await FindAsync() is { } al)
                    {
                        Nav.Open(al);
                        await Player.MusicPlayer.PlayAlbumAsync(al);
                    }
                    break;
                case "nowplaying": // nowplaying:Album|tab
                    var parts = arg.Split('|');
                    arg = parts[0];
                    if (await FindAsync() is { } np)
                    {
                        await Player.MusicPlayer.PlayAlbumAsync(np);
                        Nav.Go(new NowPlayingPage(parts.Length > 1 ? parts[1] : "queue"));
                    }
                    break;
                case "mini":
                    if (await FindAsync() is { } m)
                    {
                        await Player.PlayerLauncher.PlayAsync(m);
                        await Task.Delay(2500);
                        Player.PlayerLauncher.Current?.TogglePip();
                        Nav.Go(new SearchPage());
                    }
                    break;
            }
        }
        catch (Exception ex) { Log.Warn("debug page: " + ex.Message); }
    }

    private async void OnOnlineChanged(bool online)
    {
        OnlineDot.Fill = (System.Windows.Media.Brush)FindResource(online ? "Success" : "Warning");
        OnlineText.Text = AppState.Device.ForceOffline ? Loc.T("Offline.Forced") : online ? Loc.T("Online") : Loc.T("Offline");
        OfflineBanner.Visibility = online ? Visibility.Collapsed : Visibility.Visible;
        NavCalendar.IsEnabled = NavStats.IsEnabled = NavSearch.IsEnabled = NavHistory.IsEnabled = online;
        await BuildLibraryNavAsync();
        UpdateSyncText();
        UpdateDownloadBadge();
        if (online && AppState.User != null) await AfterOnlineAsync();
    }

    private async Task AfterOnlineAsync()
    {
        await SyncService.SyncAsync();
        DownloadManager.Pump();
        _ = DownloadManager.AutoDownloadNextAsync();
        NewEpisodeWatcher.Start();
    }

    private List<BaseItem> _views = new();

    private async Task BuildLibraryNavAsync()
    {
        LibraryNav.Children.Clear();
        if (!AppState.IsOnline || AppState.Api == null)
        {
            var off = new RadioButton { Style = (Style)FindResource("Nav"), GroupName = "nav", Content = NavContent("\uE896", Loc.T("Nav.OfflineLibrary")) };
            off.Click += (_, _) => Nav.Go(new DownloadsPage(libraryOnly: true));
            LibraryNav.Children.Add(off);
            return;
        }
        try { _views = await AppState.Api.GetViewsAsync(); }
        catch (Exception ex) { Log.Warn("views: " + ex.Message); return; }
        foreach (var v in _views)
        {
            var icon = v.CollectionType switch
            {
                "movies" => "\uE8B2",
                "tvshows" => "\uE7F4",
                "music" => "\uE8D6",
                "boxsets" => "\uE8F1",
                "livetv" => "\uE7F4",
                "homevideos" => "\uE714",
                "photos" => "\uEB9F",
                "books" => "\uE82D",
                "musicvideos" => "\uE8B2",
                "playlists" => "\uE90B",
                _ => "\uE8B7",
            };
            var rb = new RadioButton { Style = (Style)FindResource("Nav"), GroupName = "nav", Content = NavContent(icon, v.Name), Tag = v.Id };
            var view = v;
            rb.Click += (_, _) => Nav.Go(view.CollectionType == "music" ? new MusicLibraryPage(view) : new LibraryPage(view));
            LibraryNav.Children.Add(rb);
        }
        SyncNavSelection();
    }

    private static StackPanel NavContent(string glyph, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = glyph, FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Width = 26, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis });
        return sp;
    }

    private void SyncNavSelection()
    {
        switch (ContentFrame.Content)
        {
            case HomePage: NavHome.IsChecked = true; break;
            case SearchPage: NavSearch.IsChecked = true; break;
            case DownloadsPage: NavDownloads.IsChecked = true; break;
            case SettingsPage: NavSettings.IsChecked = true; break;
            case CalendarPage: NavCalendar.IsChecked = true; break;
            case StatsPage: NavStats.IsChecked = true; break;
            case AdminPage: NavAdmin.IsChecked = true; break;
            case MusicLibraryPage mp:
                foreach (RadioButton rb in LibraryNav.Children.OfType<RadioButton>()) rb.IsChecked = (rb.Tag as string) == mp.ViewId;
                break;
            case LibraryPage lp:
                if (lp.Mode == "favorites") NavFavorites.IsChecked = true;
                else if (lp.Mode == "history") NavHistory.IsChecked = true;
                else foreach (RadioButton rb in LibraryNav.Children.OfType<RadioButton>()) rb.IsChecked = (rb.Tag as string) == lp.ViewId;
                break;
        }
    }

    private void UpdateSyncText()
    {
        var n = OfflineStore.PendingCount;
        SyncText.Text = n > 0 ? string.Format(Loc.T("Sync.Pending"), n) : "";
    }

    private void UpdateDownloadBadge()
    {
        var running = OfflineStore.AllDownloads().Count(d => d.State is DownloadState.Downloading or DownloadState.Queued);
        DownloadBadge.Text = running > 0 ? running.ToString() : "";
    }

    // ------------------------------------------------------------ nav clicks

    private void NavHome_Click(object s, RoutedEventArgs e) => Nav.Go(new HomePage());
    private void NavSearch_Click(object s, RoutedEventArgs e) => Nav.Go(new SearchPage());
    private void NavFavorites_Click(object s, RoutedEventArgs e) => Nav.Go(new LibraryPage(mode: "favorites"));
    private void NavHistory_Click(object s, RoutedEventArgs e) => Nav.Go(new LibraryPage(mode: "history"));
    private void NavCalendar_Click(object s, RoutedEventArgs e) => Nav.Go(new CalendarPage());
    private void NavDownloads_Click(object s, RoutedEventArgs e) => Nav.Go(new DownloadsPage());
    private void NavStats_Click(object s, RoutedEventArgs e) => Nav.Go(new StatsPage());
    private void NavAdmin_Click(object s, RoutedEventArgs e) => Nav.Go(new AdminPage());
    private void NavSettings_Click(object s, RoutedEventArgs e) => Nav.Go(new SettingsPage());
    private void Back_Click(object s, RoutedEventArgs e) => Nav.Back();
    private async void Retry_Click(object s, RoutedEventArgs e)
    {
        if (AppState.Device.ForceOffline) AppState.SetForceOffline(false);
        else await AppState.CheckNowAsync();
    }

    private void UserButton_Click(object s, RoutedEventArgs e) => AppState.SwitchUser();

    // ------------------------------------------------------------ window

    public void ToggleTvMode()
    {
        AppState.Device.TvMode = !AppState.Device.TvMode;
        AppState.Device.Save();
        ApplyTvMode();
    }

    // ------------------------------------------------------------ player layer

    private WindowState _fsRestoreState;
    private WindowStyle _fsRestoreStyle;
    private bool _fullscreen;

    public void ShowPlayer(FrameworkElement view)
    {
        foreach (var old in PlayerLayer.Children.OfType<TrailerView>().ToList()) old.Close();
        PlayerLayer.Children.Clear();
        PlayerLayer.Children.Add(view);
        SetPlayerMini(false);
        PlayerLayer.Visibility = Visibility.Visible;
    }

    public void HidePlayer(FrameworkElement view)
    {
        if (!PlayerLayer.Children.Contains(view)) return;
        PlayerLayer.Children.Clear();
        PlayerLayer.Visibility = Visibility.Collapsed;
        SetPlayerMini(false);
        Title = "Flimmer";
        TaskbarItemInfo = null;
        Activate();
    }

    /// <summary>Mini player: small box bottom right, the pages stay usable.</summary>
    public void SetPlayerMini(bool mini)
    {
        PlayerLayer.HorizontalAlignment = mini ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        PlayerLayer.VerticalAlignment = mini ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        PlayerLayer.Width = mini ? 448 : double.NaN;
        PlayerLayer.Height = mini ? 252 : double.NaN;
        PlayerLayer.Margin = mini ? new Thickness(0, 0, 16, 16) : new Thickness(0);
    }

    public void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;
        if (on)
        {
            _fsRestoreState = WindowState;
            _fsRestoreStyle = WindowStyle;
            WindowStyle = WindowStyle.None;
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal; // re-maximize so it covers the taskbar
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStyle = _fsRestoreStyle;
            WindowState = _fsRestoreState;
        }
    }

    private void ApplyTvMode()
    {
        var tv = AppState.Device.TvMode;
        Root.LayoutTransform = tv ? new System.Windows.Media.ScaleTransform(1.5, 1.5) : null;
        if (tv)
        {
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
        }
        else if (WindowStyle == WindowStyle.None)
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = WindowState.Normal;
        }
    }

    public void BringToFront()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Minimized && AppState.Device.MinimizeToTray) Hide();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        Player.PlayerLauncher.Current?.Close();
        foreach (var t in PlayerLayer.Children.OfType<TrailerView>().ToList()) t.Close();
        AppState.Device.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal && !AppState.Device.TvMode)
        {
            AppState.Device.WindowWidth = Width;
            AppState.Device.WindowHeight = Height;
        }
        AppState.Device.Save();
        if (AppState.Device.MinimizeToTray && !_reallyQuit)
        {
            e.Cancel = true;
            Hide();
            if (!AppState.Device.TrayHintShown)
            {
                AppState.Device.TrayHintShown = true;
                AppState.Device.Save();
                App.Tray?.Notify("Flimmer", Loc.T("Tray.StillRunning"));
            }
            return;
        }
        App.Quit();
    }

    private bool _reallyQuit;
    public void Quit()
    {
        _reallyQuit = true;
        Close();
    }
}
