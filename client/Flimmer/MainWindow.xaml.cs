using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Flimmer.Core;
using Flimmer.Core.Plugins;
using Flimmer.Views;

namespace Flimmer;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Nav.Frame = ContentFrame;
        PluginRegistry.Changed += t => Dispatcher.BeginInvoke(() => ApplyPlugins(t));
        ApplyPlugins(null);
        MusicBarHost.Content = new NowPlayingBar();
        CastBarHost.Content = new CastBar();
        Core.Cast.CastSession.Changed += () =>
        {
            // the cast button shows in colour while a device is chosen
            TopCast.Foreground = Core.Cast.CastSession.Device != null ? (System.Windows.Media.Brush)FindResource("Accent") : (System.Windows.Media.Brush)FindResource("Fg");
            TopCast.ToolTip = Core.Cast.CastSession.Device is { } d ? string.Format(Loc.T("Cast.On"), d.Name) : Loc.T("Cast.Title");
        };
        SourceInitialized += (_, _) => MediaControls.Init(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        Width = AppState.Device.WindowWidth;
        Height = AppState.Device.WindowHeight;
        if (AppState.Device.WindowMaximized) WindowState = WindowState.Maximized;
        UiScript.PrepareWindow(this);
        InitLiveConnection();

        ContentFrame.Navigated += (_, _) =>
        {
            var home = ContentFrame.Content is HomePage || PluginPage.ReplacedName(ContentFrame.Content) == "home";
            BackButton.Visibility = ContentFrame.CanGoBack && !home ? Visibility.Visible : Visibility.Collapsed;
            SetDrawer(false);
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
            if (DrawerOpen && e.Key == Key.Escape) { SetDrawer(false); e.Handled = true; return; }
            // full-size player: keys go to the player even if the main window has the focus
            if (Player.PlayerLauncher.Current is { IsMini: false } pv && PlayerLayer.Visibility == Visibility.Visible)
            {
                if (e.OriginalSource is TextBox && e.Key != Key.Escape) return; // typing in the chat
                pv.OnKey(e);
                return;
            }
            if (PlayerLayer.Visibility == Visibility.Visible && PlayerLayer.Children.Count > 0 && PlayerLayer.Children[0] is ILayerView lv)
            {
                if (e.OriginalSource is not TextBox) lv.OnKey(e);
                return;
            }
            if (PlayerLayer.Visibility == Visibility.Visible && PlayerLayer.Children.Count > 0 && PlayerLayer.Children[0] is TrailerView tv && e.Key == Key.Escape)
            {
                tv.Close();
                e.Handled = true;
                return;
            }
            // shortcuts of plugins (not while typing)
            if (e.OriginalSource is not TextBox and not PasswordBox)
            {
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (PluginRegistry.Of<PluginRegistry.Shortcut>().LastOrDefault(s => s.Key == key && s.Modifiers == Keyboard.Modifiers) is { } sc)
                {
                    PluginManager.Guard(sc.Owner, "shortcut " + key, sc.Run, tellUser: true);
                    e.Handled = true;
                    return;
                }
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
        TopUserInitial.Text = UserInitial.Text;
        TopUserButton.ToolTip = $"{AppState.User.Name} · {AppState.Server.Name}";
        UserImage.Source = TopUserImage.Source = null;
        if (AppState.User.ImageTag != null && AppState.Api != null)
            UserImage.Source = TopUserImage.Source = await ImageCache.GetAsync(AppState.Api.UserImageUrl(AppState.User.Id, AppState.User.ImageTag), 80);
        ApplyHidden();
        while (ContentFrame.CanGoBack) ContentFrame.RemoveBackEntry();
        _pagesOnline = null; // the home page below is built fresh
        OnOnlineChanged(AppState.IsOnline);
        DownloadManager.Start();
        NavHome.IsChecked = true;
        Nav.Go(new HomePage());
        if (AppState.IsOnline) _ = AfterOnlineAsync();
        await OpenDebugPageAsync(Environment.GetEnvironmentVariable("FLIMMER_DEBUG_PAGE"));
        _ = UiScript.RunAsync(this, OpenDebugPageAsync);
    }

    /// <summary>Test hook (only with FLIMMER_HOME set): FLIMMER_DEBUG_PAGE = search | downloads | settings | calendar | stats | admin | details:Name | play:Name</summary>
    private static async Task OpenDebugPageAsync(string? page)
    {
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
                case "library": // library:Name – opens a library (Filme, Serien, ...)
                    if (AppState.Api != null && Find(await AppState.Api.GetViewsAsync()) is { } lib) Nav.Open(lib);
                    break;
                case "home": Nav.Go(new HomePage()); break;
                case "plugins": Nav.Go(new PluginsPage()); break;
                case "plugincatalog": Nav.Go(new PluginsPage("catalog")); break;
                case "pluginrepos": Nav.Go(new PluginsPage("repos")); break;
                case "plugininstall": // plugininstall:<file> – installs without asking (tests)
                    Log.Info("debug plugin install: " + (PluginsPage.InstallFile(arg, ask: false) ? "ok" : "failed"));
                    break;
                case "pluginrepo": // pluginrepo:<url> – adds a catalog address (tests)
                    PluginCatalog.AddRepository(arg);
                    break;
                case "pluginpage": // pluginpage:<title of a plugin menu entry>
                    if (PluginRegistry.Of<PluginRegistry.MenuEntry>().FirstOrDefault(m => m.Title.Contains(arg, StringComparison.OrdinalIgnoreCase)) is { } me) OpenPluginEntry(me);
                    break;
                case "pluginoff": case "pluginon": // pluginoff:<id>
                    if (PluginManager.Find(arg) is { } pl) PluginManager.SetEnabled(pl, page.StartsWith("pluginon"));
                    break;
                case "pluginremove":
                    if (PluginManager.Find(arg) is { } pr) PluginManager.Uninstall(pr);
                    break;
                case "downloads": Nav.Go(new DownloadsPage()); break;
                case "settings": Nav.Go(new SettingsPage()); break;
                case "calendar": Nav.Go(new CalendarPage()); break;
                case "stats": Nav.Go(new StatsPage()); break;
                case "admin": Nav.Go(new AdminPage()); break;
                case "details": if (await FindAsync() is { } d) Nav.Open(d); break;
                case "trailer": // trailer:Name – opens the details page and its trailer (the server copy first)
                    if (await FindAsync() is { } tr && AppState.Api != null)
                    {
                        Nav.Open(tr);
                        var list = AppState.HasPlugin("trailers") ? (await AppState.Api.GetTrailersAsync(tr.Id)).Where(t => t.Official).ToList() : new();
                        Log.Info("debug trailer: " + string.Join(", ", list.Select(t => t.Site + ":" + t.Name)));
                        if (list.Count > 0) TrailerWindow.Open(Application.Current.MainWindow, list, tr.Name);
                    }
                    break;
                case "play": if (await FindAsync() is { } p) await Player.PlayerLauncher.PlayAsync(p); break;
                case "clicks": // clicks:Name|Name|Other – several play clicks right after each other (impatient clicks on a slow line)
                {
                    var found = new List<BaseItem>();
                    foreach (var n in arg.Split('|'))
                        if (AppState.Api != null && (await AppState.Api.SearchAsync(n)).FirstOrDefault(i => i.Name.Contains(n, StringComparison.OrdinalIgnoreCase)) is { } it) found.Add(it);
                    Log.Info("debug clicks: " + string.Join(", ", found.Select(f => f.Name)));
                    await Task.WhenAll(found.Select(f => Player.PlayerLauncher.PlayAsync(f)).ToList());
                    break;
                }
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
                case "photos": // photos[:timeline]
                    if (AppState.Api != null && (await AppState.Api.GetViewsAsync()).FirstOrDefault(v => v.CollectionType is "homevideos" or "photos") is { } pv)
                    {
                        var pg = new PhotoLibraryPage(pv);
                        Nav.Go(pg);
                        if (arg == "timeline") { await Task.Delay(800); await pg.SetTabAsync("timeline"); }
                    }
                    break;
                case "podcasts": Nav.Go(new PodcastsPage()); break;
                case "sync": Nav.Go(new SyncPlayPage()); break;
                case "menu": ((MainWindow)Application.Current.MainWindow).SetDrawer(true); break;
                case "usermenu": { var w = (MainWindow)Application.Current.MainWindow; w.TopUser_Click(w, new RoutedEventArgs()); break; }
                case "castmenu": { var w = (MainWindow)Application.Current.MainWindow; Views.CastDialog.Show(w.TopCast); break; }
                case "cast": // cast:Name – first device found plays the title
                    {
                        var found = await Core.Cast.CastSession.SearchAsync();
                        if (found.Count > 0 && await FindAsync() is { } ci)
                        {
                            await Core.Cast.CastSession.SelectAsync(found.First(d => d.Kind == Core.Cast.CastKind.Dlna));
                            await Player.PlayerLauncher.PlayAsync(ci, fromStart: true);
                        }
                        break;
                    }
                case "podcast": Nav.Go(new PodcastPage(arg)); break;
                case "photo": if (await FindAsync() is { } ph) await PhotoViewer.OpenSingleAsync(ph); break;
                case "book": if (await FindAsync() is { } bk) Nav.Open(bk); break;
                case "read": if (await FindAsync() is { } rd) BookReader.Open(rd); break;
                case "livetv": // livetv[:tab]
                    var tvView = AppState.Api != null ? (await AppState.Api.GetViewsAsync()).FirstOrDefault(v => v.CollectionType == "livetv") : null;
                    Nav.Go(new LiveTvPage(tvView, string.IsNullOrEmpty(arg) ? "channels" : arg));
                    break;
                case "tvprogram":
                    if (Nav.Frame?.Content is LiveTvPage ltp) await ltp.OpenFirstUpcomingAsync();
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

    /// <summary>Online state the shown pages were built for (null = no session yet).</summary>
    private bool? _pagesOnline;

    private async void OnOnlineChanged(bool online)
    {
        // Back online (e.g. Windows start: the window loads hidden before the network/VPN is up):
        // the page was built offline ("Du bist offline …"), so it is loaded again.
        var cameOnline = online && _pagesOnline == false && AppState.User != null;
        _pagesOnline = online;
        if (cameOnline)
        {
            Log.Info("back online: reloading the page");
            ContentFrame.Refresh();
        }
        OnlineDot.Fill = TopOnlineDot.Fill = (System.Windows.Media.Brush)FindResource(online ? "Success" : "Warning");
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
        StartPodcastChecks();
        if (!_pluginUpdatesChecked)
        {
            _pluginUpdatesChecked = true;
            _ = PluginCatalog.CheckUpdatesQuietlyAsync();
        }
        ServerSocket.Start();
        DiscordRpc.Warmup();
        OtherDevicePresence.Start();
    }

    private static bool _pluginUpdatesChecked;

    // ------------------------------------------------------------ plugins

    private void ApplyPlugins(Type? t)
    {
        if (t == null || t == typeof(PluginRegistry.MenuEntry)) BuildPluginNav();
        if (t == null || t == typeof(PluginRegistry.Button)) BuildTopPluginButtons();
        if (t == null || t == typeof(PluginRegistry.Hidden)) ApplyHidden();
        if (t == null || t == typeof(PluginRegistry.Logo)) ApplyLogo();
    }

    private void BuildPluginNav()
    {
        PluginNav.Children.Clear();
        var entries = PluginRegistry.Of<PluginRegistry.MenuEntry>();
        PluginNavHeader.Visibility = entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var me in entries)
        {
            var entry = me;
            var rb = new RadioButton { Style = (Style)FindResource("Nav"), GroupName = "nav", Content = NavContent(string.IsNullOrEmpty(me.Icon) ? "\uEA86" : me.Icon, me.Title), Tag = me };
            rb.Click += (_, _) => OpenPluginEntry(entry);
            PluginNav.Children.Add(rb);
        }
    }

    private static void OpenPluginEntry(PluginRegistry.MenuEntry me)
    {
        var el = PluginManager.Guard<FrameworkElement?>(me.Owner, "menu entry " + me.Title, () => me.Create(), null, tellUser: true);
        if (el != null) Nav.Go(PluginPage.Wrap(el, me.Title, me.Owner));
    }

    private void BuildTopPluginButtons()
    {
        TopPluginButtons.Children.Clear();
        foreach (var b in PluginRegistry.Of<PluginRegistry.Button>().Where(b => !b.InPlayer))
        {
            var reg = b;
            var btn = new Button { Style = (Style)FindResource("Icon"), Content = b.Icon, ToolTip = string.IsNullOrEmpty(b.ToolTip) ? null : b.ToolTip };
            btn.Click += (_, _) => PluginManager.Guard(reg.Owner, "top bar button", () => reg.Click(btn), tellUser: true);
            TopPluginButtons.Children.Add(btn);
        }
    }

    private void ApplyHidden()
    {
        void Set(UIElement el, string name, bool onlineOnly = false) => el.Visibility = PluginRegistry.IsHidden(name) ? Visibility.Collapsed : Visibility.Visible;
        Set(NavHome, "menu.home");
        Set(NavSearch, "menu.search");
        Set(LibraryNav, "menu.libraries");
        Set(LibraryNavHeader, "menu.libraries");
        Set(NavFavorites, "menu.favorites");
        Set(NavHistory, "menu.history");
        Set(NavCalendar, "menu.calendar");
        Set(NavPodcasts, "menu.podcasts");
        Set(NavSync, "menu.sync");
        Set(NavDownloads, "menu.downloads");
        Set(NavStats, "menu.stats");
        NavAdmin.Visibility = AppState.IsAdmin && !PluginRegistry.IsHidden("menu.admin") ? Visibility.Visible : Visibility.Collapsed;
        Set(TopSearch, "topbar.search");
        Set(TopCast, "topbar.cast");
        Set(TopDownloads, "topbar.downloads");
    }

    private System.Windows.Media.ImageSource? _defaultLogo;

    private void ApplyLogo()
    {
        _defaultLogo ??= LogoImage.Source;
        var logos = PluginRegistry.Of<PluginRegistry.Logo>();
        LogoText.Text = logos.LastOrDefault(l => l.Text != null)?.Text ?? Branding.AppName;
        LogoImage.Source = logos.LastOrDefault(l => l.Image != null)?.Image ?? _defaultLogo;
    }

    /// <summary>Live connection: watching together and remote control from other Jellyfin apps.</summary>
    private void InitLiveConnection()
    {
        SyncPlay.Init();
        SyncPlay.TargetFactory = () => new Player.PlayerSyncTarget();
        SyncPlay.Notice += t => Dispatcher.BeginInvoke(() => { if (Player.PlayerLauncher.Current == null) App.Tray?.Notify(Loc.T("Sync.Title"), t); });
        ServerSocket.Message += (type, data) => Dispatcher.BeginInvoke(() => _ = OnRemoteAsync(type, data));
    }

    private async Task OnRemoteAsync(string type, System.Text.Json.Nodes.JsonNode? data)
    {
        try
        {
            var pv = Player.PlayerLauncher.Current;
            switch (type)
            {
                case "Playstate":
                    var cmd = (string?)data?["Command"] ?? "";
                    var ticks = (long?)data?["SeekPositionTicks"];
                    if (pv != null) pv.RemotePlaystate(cmd, ticks);
                    else if (Player.MusicPlayer.Current != null) Player.MusicPlayer.Remote(cmd, ticks);
                    break;
                case "Play":
                    var ids = data?["ItemIds"]?.AsArray().Select(x => (string?)x).Where(x => x != null).Cast<string>().ToList() ?? new();
                    if (ids.Count == 0 || AppState.Api == null) break;
                    var start = (long?)data?["StartPositionTicks"] ?? 0;
                    var items = new List<BaseItem>();
                    foreach (var id in ids.Take(200)) items.Add(await AppState.Api.GetItemAsync(id));
                    var idx = Math.Clamp((int?)data?["StartIndex"] ?? 0, 0, items.Count - 1);
                    if (items[idx].Type == "Audio") await Player.MusicPlayer.PlayAsync(items, idx);
                    else await Player.PlayerLauncher.PlayAsync(items[idx], startTicks: start > 0 ? start : null);
                    break;
                case "GeneralCommand":
                    var name = (string?)data?["Name"];
                    var args = data?["Arguments"];
                    if (name == "DisplayMessage")
                    {
                        // chat messages of the Flimmer plugin arrive in the chat itself
                        var header = (string?)args?["Header"] ?? "Jellyfin";
                        if (SyncPlay.InGroup && SyncPlay.ChatAvailable) break;
                        App.Tray?.Notify(header, (string?)args?["Text"] ?? "");
                    }
                    else if (name is "SetVolume" && pv != null && double.TryParse((string?)args?["Volume"], out var v)) pv.SetVolume(v);
                    else if (name is "ToggleMute" or "Mute" or "Unmute" && pv != null) pv.ToggleMute();
                    else if (name == "ToggleFullscreen") ToggleFullscreen();
                    break;
            }
        }
        catch (Exception ex) { Log.Warn($"remote {type}: {ex.Message}"); }
    }

    private System.Windows.Threading.DispatcherTimer? _podTimer;

    /// <summary>New podcast episodes: checked after start and then every two hours.</summary>
    private void StartPodcastChecks()
    {
        async Task Check()
        {
            try { await Podcasts.CheckNewAsync(notify: (t, x) => { if (AppState.Prefs.NotifyNewEpisodes) App.Tray?.Notify(t, x); }); }
            catch (Exception ex) { Log.Warn("podcast check: " + ex.Message); }
        }
        if (_podTimer != null) return;
        _podTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _podTimer.Tick += async (_, _) => await Check();
        _podTimer.Start();
        _ = Check();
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
            rb.Click += (_, _) => Nav.Open(view);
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
        switch (PluginPage.ReplacedName(ContentFrame.Content))
        {
            case "home": NavHome.IsChecked = true; return;
            case "search": NavSearch.IsChecked = true; return;
            case "favorites": NavFavorites.IsChecked = true; return;
            case "history": NavHistory.IsChecked = true; return;
            case "calendar": NavCalendar.IsChecked = true; return;
            case "podcasts": NavPodcasts.IsChecked = true; return;
            case "sync": NavSync.IsChecked = true; return;
            case "downloads": NavDownloads.IsChecked = true; return;
            case "stats": NavStats.IsChecked = true; return;
        }
        switch (ContentFrame.Content)
        {
            case PluginsPage: NavPlugins.IsChecked = true; break;
            case HomePage: NavHome.IsChecked = true; break;
            case SearchPage: NavSearch.IsChecked = true; break;
            case DownloadsPage: NavDownloads.IsChecked = true; break;
            case SettingsPage: NavSettings.IsChecked = true; break;
            case CalendarPage: NavCalendar.IsChecked = true; break;
            case PodcastsPage or PodcastPage: NavPodcasts.IsChecked = true; break;
            case SyncPlayPage: NavSync.IsChecked = true; break;
            case StatsPage: NavStats.IsChecked = true; break;
            case AdminPage: NavAdmin.IsChecked = true; break;
            case MusicLibraryPage mp:
                foreach (RadioButton rb in LibraryNav.Children.OfType<RadioButton>()) rb.IsChecked = (rb.Tag as string) == mp.ViewId;
                break;
            case PhotoLibraryPage pp when pp.ViewId != null:
                foreach (RadioButton rb in LibraryNav.Children.OfType<RadioButton>()) rb.IsChecked = (rb.Tag as string) == pp.ViewId;
                break;
            case LiveTvPage:
                foreach (RadioButton rb in LibraryNav.Children.OfType<RadioButton>()) rb.IsChecked = _views.FirstOrDefault(v => v.Id == rb.Tag as string)?.CollectionType == "livetv";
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
        SyncText.Text = TopSyncText.Text = n > 0 ? string.Format(Loc.T("Sync.Pending"), n) : "";
    }

    private void UpdateDownloadBadge()
    {
        var running = OfflineStore.AllDownloads().Count(d => d.State is DownloadState.Downloading or DownloadState.Queued);
        DownloadBadge.Text = TopDownloadBadge.Text = running > 0 ? running.ToString() : "";
        TopDownloadBadgeBox.Visibility = running > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------ nav clicks

    private void NavHome_Click(object s, RoutedEventArgs e) => Nav.Go(new HomePage());
    private void NavSearch_Click(object s, RoutedEventArgs e) => Nav.Go(new SearchPage());
    private void NavFavorites_Click(object s, RoutedEventArgs e) => Nav.Go(new LibraryPage(mode: "favorites"));
    private void NavHistory_Click(object s, RoutedEventArgs e) => Nav.Go(new LibraryPage(mode: "history"));
    private void NavCalendar_Click(object s, RoutedEventArgs e) => Nav.Go(new CalendarPage());
    private void NavPodcasts_Click(object s, RoutedEventArgs e) => Nav.Go(new PodcastsPage());
    private void NavSync_Click(object s, RoutedEventArgs e) => Nav.Go(new SyncPlayPage());
    private void NavDownloads_Click(object s, RoutedEventArgs e) => Nav.Go(new DownloadsPage());
    private void NavStats_Click(object s, RoutedEventArgs e) => Nav.Go(new StatsPage());
    private void NavAdmin_Click(object s, RoutedEventArgs e) => Nav.Go(new AdminPage());
    private void NavSettings_Click(object s, RoutedEventArgs e) => Nav.Go(new SettingsPage());
    private void NavPlugins_Click(object s, RoutedEventArgs e) => Nav.Go(new PluginsPage());
    private void Back_Click(object s, RoutedEventArgs e) => Nav.Back();
    private async void Retry_Click(object s, RoutedEventArgs e)
    {
        if (AppState.Device.ForceOffline) AppState.SetForceOffline(false);
        else await AppState.CheckNowAsync();
    }

    private void UserButton_Click(object s, RoutedEventArgs e) => AppState.SwitchUser();

    // ------------------------------------------------------------ top bar and menu (like Jellyfin)

    public bool DrawerOpen => Sidebar.Visibility == Visibility.Visible;

    public void SetDrawer(bool open)
    {
        Sidebar.Visibility = DrawerShade.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open)
        {
            var anim = new System.Windows.Media.Animation.DoubleAnimation(-280, 0, TimeSpan.FromMilliseconds(160))
            { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };
            var t = new System.Windows.Media.TranslateTransform();
            Sidebar.RenderTransform = t;
            t.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, anim);
        }
    }

    private void Menu_Click(object s, RoutedEventArgs e) => SetDrawer(!DrawerOpen);
    private void DrawerShade_Click(object s, MouseButtonEventArgs e) => SetDrawer(false);

    internal void TopUser_Click(object s, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = TopUserButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Item(string text, string glyph, Action a)
        {
            var mi = new MenuItem { Header = text, Icon = new TextBlock { Text = glyph, FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") } };
            mi.Click += (_, _) => a();
            m.Items.Add(mi);
        }
        m.Items.Add(new MenuItem { Header = $"{AppState.User?.Name} · {(AppState.IsOnline ? Loc.T("Online") : Loc.T("Offline"))}", IsEnabled = false });
        m.Items.Add(new Separator());
        Item(Loc.T("Nav.Settings"), "\uE713", () => Nav.Go(new SettingsPage()));
        Item(Loc.T("Nav.Plugins"), "\uEA86", () => Nav.Go(new PluginsPage()));
        if (AppState.IsAdmin) Item(Loc.T("Nav.Admin"), "\uE7EF", () => Nav.Go(new AdminPage()));
        Item(Loc.T("Nav.TvMode"), "\uE7F4", ToggleTvMode);
        Item(Loc.T("Nav.SwitchUser"), "\uE748", AppState.SwitchUser);
        m.IsOpen = true;
    }

    private void Cast_Click(object s, RoutedEventArgs e) => Views.CastDialog.Show(TopCast);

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
        Title = Branding.AppName;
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

    public bool IsFullscreen => _fullscreen;
    public void ToggleFullscreen() => SetFullscreen(!_fullscreen);

    public void SetFullscreen(bool on)
    {
        if (on == _fullscreen || UiScript.Offscreen) return;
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
        ShowInTaskbar = true;
        if (WindowState == WindowState.Minimized) WindowState = AppState.Device.WindowMaximized ? WindowState.Maximized : WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    // Minimizing keeps the window in the taskbar (the player keeps playing). Only closing (X) sends it to the tray
    // when "Beim Schließen im Tray weiterlaufen" is on – before, minimizing hid it too and it could only be found
    // again via the tray icon.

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
