using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Flimmer.Core;
using Flimmer.Player;

namespace Flimmer.Views;

public sealed class SettingsPage : SimplePage
{
    private static DeviceSettings D => AppState.Device;
    private static UserPrefs P => AppState.Prefs;

    public SettingsPage() : base(Loc.T("Nav.Settings"))
    {
        Build();
    }

    private void SaveDevice() => D.Save();
    private void SavePrefs() => AppState.SavePrefs();

    // ------------------------------------------------------------ controls

    private StackPanel Section(string title)
    {
        H2(title).Margin = new Thickness(0, 26, 0, 6);
        var sp = new StackPanel { MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        Card(sp);
        return sp;
    }

    private static DockPanel Row(Panel into, string label, UIElement control, string? hint = null)
    {
        var dp = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        DockPanel.SetDock(control, Dock.Right);
        dp.Children.Add(control);
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) };
        sp.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        if (hint != null) sp.Children.Add(new TextBlock { Text = hint, Foreground = B("Fg3"), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        dp.Children.Add(sp);
        into.Children.Add(dp);
        return dp;
    }

    private static void Toggle(Panel into, string label, bool value, Action<bool> set, string? hint = null)
    {
        var cb = new CheckBox { IsChecked = value, VerticalAlignment = VerticalAlignment.Center };
        cb.Click += (_, _) => set(cb.IsChecked == true);
        Row(into, label, cb, hint);
    }

    private static void Choice(Panel into, string label, string value, (string key, string text)[] options, Action<string> set, string? hint = null)
    {
        var combo = new ComboBox { Width = 230 };
        foreach (var (k, t) in options) combo.Items.Add(new ComboBoxItem { Content = t, Tag = k, IsSelected = k == value });
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem { Tag: string k }) set(k); };
        Row(into, label, combo, hint);
    }

    private static void Number(Panel into, string label, double value, double min, double max, double step, string unit, Action<double> set, string? hint = null)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var slider = new Slider { Width = 170, Minimum = min, Maximum = max, Value = value, TickFrequency = step, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock { Width = 70, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Text = $"{value:0.##} {unit}" };
        slider.ValueChanged += (_, e) => { text.Text = $"{e.NewValue:0.##} {unit}"; set(e.NewValue); };
        sp.Children.Add(slider);
        sp.Children.Add(text);
        Row(into, label, sp, hint);
    }

    private static void Text(Panel into, string label, string value, Action<string> set, string? hint = null)
    {
        var tb = new TextBox { Width = 230, Text = value };
        tb.LostFocus += (_, _) => set(tb.Text.Trim());
        Row(into, label, tb, hint);
    }

    private static Button Action(Panel into, string label, string button, Action run, string? hint = null)
    {
        var b = new Button { Content = button, MinWidth = 120 };
        b.Click += (_, _) => run();
        Row(into, label, b, hint);
        return b;
    }

    private static readonly (string, string)[] Languages =
    {
        ("", "Server-Standard"), ("ger", "Deutsch"), ("jpn", "Japanisch"), ("eng", "Englisch"), ("fre", "Französisch"), ("spa", "Spanisch"), ("ita", "Italienisch"), ("kor", "Koreanisch"),
    };

    // ------------------------------------------------------------ build

    private void Build()
    {
        // Playback
        var pl = Section(Loc.T("Set.Playback"));
        Choice(pl, Loc.T("Set.AudioLang"), P.PreferredAudioLanguage, Languages, v => { P.PreferredAudioLanguage = v; SavePrefs(); });
        Choice(pl, Loc.T("Set.SubLang"), P.PreferredSubtitleLanguage, Languages.Skip(1).ToArray(), v => { P.PreferredSubtitleLanguage = v; SavePrefs(); });
        Choice(pl, Loc.T("Set.SubMode"), P.SubtitleMode, new[]
        {
            ("smart", Loc.T("Set.SubSmart")), ("always", Loc.T("Set.SubAlways")), ("forced", Loc.T("Set.SubForced")), ("none", Loc.T("Set.SubNone")),
        }, v => { P.SubtitleMode = v; SavePrefs(); }, Loc.T("Set.SubModeHint"));
        Toggle(pl, Loc.T("Set.PreferDirect"), P.PreferDirectPlay, v => { P.PreferDirectPlay = v; SavePrefs(); }, Loc.T("Set.PreferDirectHint"));
        Choice(pl, Loc.T("Set.MaxBitrate"), P.MaxStreamingBitrate.ToString(), new[]
        {
            ("120000000", Loc.T("Set.Maximum")), ("40000000", "40 Mbit/s"), ("20000000", "20 Mbit/s"), ("10000000", "10 Mbit/s"), ("4000000", "4 Mbit/s"), ("1500000", "1,5 Mbit/s"),
        }, v => { P.MaxStreamingBitrate = long.Parse(v); SavePrefs(); });
        Toggle(pl, Loc.T("Set.HwDecode"), D.HardwareDecoding, v => { D.HardwareDecoding = v; SaveDevice(); });
        Toggle(pl, Loc.T("Set.Hdr"), P.HdrToneMapping, v => { P.HdrToneMapping = v; SavePrefs(); }, Loc.T("Set.HdrHint"));
        Text(pl, Loc.T("Set.Passthrough"), P.AudioPassthrough, v => { P.AudioPassthrough = v; SavePrefs(); }, Loc.T("Set.PassthroughHint"));
        Number(pl, Loc.T("Set.MaxVolume"), P.MaxVolume, 100, 300, 10, "%", v => { P.MaxVolume = (int)v; SavePrefs(); });
        Toggle(pl, Loc.T("Set.Normalize"), P.NormalizeVolume, v => { P.NormalizeVolume = v; SavePrefs(); });
        Toggle(pl, Loc.T("Set.WheelVolume"), P.WheelVolume, v => { P.WheelVolume = v; SavePrefs(); }, Loc.T("Set.WheelVolumeHint"));
        Number(pl, Loc.T("Set.Speed"), P.DefaultSpeed, 0.5, 3, 0.25, "x", v => { P.DefaultSpeed = v; SavePrefs(); });

        // Buffer (the user's own wish)
        var bu = Section(Loc.T("Set.Buffer"));
        Muted(Loc.T("Set.BufferHint"), bu);
        Number(bu, Loc.T("Set.StartDelay"), P.StartDelaySeconds, 0, 60, 1, "s", v => { P.StartDelaySeconds = (int)v; SavePrefs(); }, Loc.T("Set.StartDelayHint"));
        Number(bu, Loc.T("Set.BufferAhead"), P.BufferAheadSeconds, 30, 900, 30, "s", v => { P.BufferAheadSeconds = (int)v; SavePrefs(); }, Loc.T("Set.BufferAheadHint"));
        Toggle(bu, Loc.T("Set.Prefetch"), P.PrefetchNextEpisode, v => { P.PrefetchNextEpisode = v; SavePrefs(); }, Loc.T("Set.PrefetchHint"));
        Number(bu, Loc.T("Set.BufferMax"), P.BufferMaxMb, 128, 4096, 128, "MB", v => { P.BufferMaxMb = (int)v; SavePrefs(); }, Loc.T("Set.BufferMaxHint"));
        Number(bu, Loc.T("Set.Connections"), P.StreamConnections, 1, 8, 1, "", v => { P.StreamConnections = (int)v; SavePrefs(); }, Loc.T("Set.ConnectionsHint"));

        // Episodes
        var ep = Section(Loc.T("Set.Episodes"));
        Toggle(ep, Loc.T("Set.AutoNext"), P.AutoPlayNext, v => { P.AutoPlayNext = v; SavePrefs(); });
        Number(ep, Loc.T("Set.Countdown"), P.NextCountdownSeconds, 3, 30, 1, "s", v => { P.NextCountdownSeconds = (int)v; SavePrefs(); });
        Choice(ep, Loc.T("Set.Intro"), P.IntroMode, new[] { ("button", Loc.T("Set.ModeButton")), ("auto", Loc.T("Set.ModeAuto")), ("off", Loc.T("Set.ModeOff")) },
            v => { P.IntroMode = v; SavePrefs(); }, Loc.T("Set.IntroHint"));
        Choice(ep, Loc.T("Set.Credits"), P.CreditsMode, new[] { ("button", Loc.T("Set.ModeButton")), ("auto", Loc.T("Set.ModeAuto")), ("off", Loc.T("Set.ModeOff")) },
            v => { P.CreditsMode = v; SavePrefs(); });
        Number(ep, Loc.T("Set.StillWatching"), P.StillWatchingAfter, 0, 10, 1, Loc.T("Common.Episodes"), v => { P.StillWatchingAfter = (int)v; SavePrefs(); }, Loc.T("Set.StillWatchingHint"));

        // Subtitles look
        var su = Section(Loc.T("Set.SubStyle"));
        Number(su, Loc.T("Set.SubSize"), P.SubtitleSize, 20, 90, 2, "", v => { P.SubtitleSize = (int)v; SavePrefs(); });
        Choice(su, Loc.T("Set.SubColor"), P.SubtitleColor, new[] { ("#FFFFFF", Loc.T("Color.White")), ("#FFFF66", Loc.T("Color.Yellow")), ("#B4F0FF", Loc.T("Color.LightBlue")), ("#E0E0E0", Loc.T("Color.Grey")) },
            v => { P.SubtitleColor = v; SavePrefs(); });
        Number(su, Loc.T("Set.SubBorder"), P.SubtitleBorderSize, 0, 8, 0.5, "", v => { P.SubtitleBorderSize = v; SavePrefs(); });
        Toggle(su, Loc.T("Set.SubOverrideAss"), P.SubtitleOverrideAssStyle, v => { P.SubtitleOverrideAssStyle = v; SavePrefs(); }, Loc.T("Set.SubOverrideAssHint"));

        // Downloads
        var dl = Section(Loc.T("Nav.Downloads"));
        Action(dl, Loc.T("Set.DlFolder"), Loc.T("Set.Choose"), () =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = D.DownloadFolder };
            if (dlg.ShowDialog() == true)
            {
                D.DownloadFolder = dlg.FolderName;
                SaveDevice();
                Nav.Go(new SettingsPage());
            }
        }, D.DownloadFolder);
        Choice(dl, Loc.T("Set.DlQuality"), P.DownloadQuality, new[] { ("original", Loc.T("Dl.Original")), ("1080p", "1080p"), ("720p", "720p"), ("480p", "480p") },
            v => { P.DownloadQuality = v; SavePrefs(); });
        Number(dl, Loc.T("Set.DlLimit"), D.DownloadLimitGb, 5, 2000, 5, "GB", v => { D.DownloadLimitGb = v; SaveDevice(); });
        Number(dl, Loc.T("Set.DlParallel"), D.MaxParallelDownloads, 1, 6, 1, "", v => { D.MaxParallelDownloads = (int)v; SaveDevice(); });
        Number(dl, Loc.T("Set.DlBandwidth"), D.BandwidthLimitKBs / 1024.0, 0, 100, 1, "MB/s", v => { D.BandwidthLimitKBs = (int)(v * 1024); SaveDevice(); }, Loc.T("Set.DlBandwidthHint"));
        Toggle(dl, Loc.T("Set.DlMetered"), D.SkipMeteredConnections, v => { D.SkipMeteredConnections = v; SaveDevice(); }, Loc.T("Set.DlMeteredHint"));
        Number(dl, Loc.T("Set.DlAutoNext"), P.AutoDownloadNext, 0, 10, 1, Loc.T("Common.Episodes"), v => { P.AutoDownloadNext = (int)v; SavePrefs(); }, Loc.T("Set.DlAutoNextHint"));
        Toggle(dl, Loc.T("Set.DlSubs"), P.DownloadSubtitles, v => { P.DownloadSubtitles = v; SavePrefs(); });
        Toggle(dl, Loc.T("Set.DlNotify"), D.NotifyDownloadDone, v => { D.NotifyDownloadDone = v; SaveDevice(); });
        Choice(dl, Loc.T("Set.Conflict"), D.ConflictMode, new[] { ("ask", Loc.T("Set.ConflictAsk")), ("furthest", Loc.T("Set.ConflictFurthest")) },
            v => { D.ConflictMode = v; SaveDevice(); }, Loc.T("Set.ConflictHint"));

        // Music
        var mu = Section(Loc.T("Set.Music"));
        Toggle(mu, Loc.T("Set.MusicGapless"), P.MusicGapless, v => { P.MusicGapless = v; SavePrefs(); }, Loc.T("Set.MusicGaplessHint"));
        Toggle(mu, Loc.T("Set.MusicAutoRadio"), P.MusicAutoRadio, v => { P.MusicAutoRadio = v; SavePrefs(); }, Loc.T("Set.MusicAutoRadioHint"));
        Action(mu, Loc.T("Music.Equalizer"), Loc.T("Set.OpenEqualizer"), () => Nav.Go(new NowPlayingPage("eq")));

        // Home rows
        var home = Section(Loc.T("Set.Home"));
        BuildHomeRows(home);

        // General
        var ge = Section(Loc.T("Set.General"));
        Choice(ge, Loc.T("Set.Language"), D.Language, new[] { ("de", "Deutsch"), ("en", "English") }, v => { D.Language = v; SaveDevice(); Dialogs.Info(Loc.T("Set.RestartNeeded")); });
        Toggle(ge, Loc.T("Set.Tray"), D.MinimizeToTray, v => { D.MinimizeToTray = v; SaveDevice(); });
        Toggle(ge, Loc.T("Set.Autostart"), D.StartWithWindows, v => { D.StartWithWindows = v; SaveDevice(); Autostart.Apply(v); }, Loc.T("Set.AutostartHint"));
        Toggle(ge, Loc.T("Set.TvMode"), D.TvMode, v => { if (v != D.TvMode) (Application.Current.MainWindow as MainWindow)?.ToggleTvMode(); }, Loc.T("Set.TvModeHint"));
        Toggle(ge, Loc.T("Set.Backdrops"), P.ShowBackdrops, v => { P.ShowBackdrops = v; SavePrefs(); });
        Toggle(ge, Loc.T("Set.NotifyEpisodes"), P.NotifyNewEpisodes, v => { P.NotifyNewEpisodes = v; SavePrefs(); });
        Toggle(ge, Loc.T("Set.Discord"), P.DiscordPresence, v => { P.DiscordPresence = v; SavePrefs(); if (!v) _ = DiscordRpc.ClearAsync(); },
            AppState.Plugin?.DiscordClientId is { Length: > 0 } ? Loc.T("Set.DiscordFromServer") : Loc.T("Set.DiscordHint"));
        Toggle(ge, Loc.T("Set.DiscordOther"), P.DiscordOtherDevices, v => { P.DiscordOtherDevices = v; SavePrefs(); }, Loc.T("Set.DiscordOtherHint"));
        if (AppState.Plugin?.DiscordClientId is not { Length: > 0 })
            Text(ge, Loc.T("Set.DiscordId"), D.DiscordClientId ?? "", v => { D.DiscordClientId = v; SaveDevice(); });
        Text(ge, Loc.T("Set.Jellyseerr"), D.JellyseerrUrl ?? AppState.Plugin?.JellyseerrUrl ?? "", v => { D.JellyseerrUrl = v; SaveDevice(); }, Loc.T("Set.JellyseerrHint"));
        Number(ge, Loc.T("Set.CacheSize"), D.ImageCacheMb, 100, 5000, 100, "MB", v => { D.ImageCacheMb = (int)v; SaveDevice(); });
        Action(ge, string.Format(Loc.T("Set.CacheUsed"), ImageCache.SizeBytes() / 1024 / 1024), Loc.T("Set.CacheClear"), () => { ImageCache.Clear(); Dialogs.Info(Loc.T("Set.CacheCleared")); });

        // Plugins
        var plg = Section(Loc.T("Set.Plugins"));
        var plugins = Core.Plugins.PluginManager.Plugins;
        Action(plg, string.Format(Loc.T("Set.PluginsCount"), plugins.Count, plugins.Count(p => p.Status == Core.Plugins.PluginStatus.Running)),
            Loc.T("Set.PluginsManage"), () => Nav.Go(new PluginsPage()), Loc.T("Plg.Intro"));

        // Keys
        var keys = Section(Loc.T("Set.Keys"));
        Muted(Loc.T("Set.KeysHint"), keys);
        foreach (var action in PlayerView.DefaultKeys.Keys)
        {
            var b = new Button { Content = PlayerView.KeyFor(action).ToString(), MinWidth = 120 };
            var a = action;
            b.Click += (_, _) =>
            {
                b.Content = Loc.T("Set.PressKey");
                void Handler(object s, KeyEventArgs e)
                {
                    e.Handled = true;
                    b.PreviewKeyDown -= Handler;
                    var k = e.Key == Key.System ? e.SystemKey : e.Key;
                    if (k == Key.Escape) { b.Content = PlayerView.KeyFor(a).ToString(); return; }
                    P.KeyBindings[a] = k.ToString();
                    SavePrefs();
                    b.Content = k.ToString();
                }
                b.PreviewKeyDown += Handler;
                b.Focus();
            };
            Row(keys, Loc.T("Key." + action), b);
        }
        Action(keys, Loc.T("Set.KeysReset"), Loc.T("Common.Reset"), () => { P.KeyBindings.Clear(); SavePrefs(); Nav.Go(new SettingsPage()); });

        // Account
        var acc = Section(Loc.T("Set.Account"));
        Row(acc, $"{AppState.User?.Name} @ {AppState.Server?.Name}", new TextBlock { Text = AppState.Api?.BaseUrl ?? "", Foreground = B("Fg3") });
        Action(acc, Loc.T("Set.QuickConnectOther"), Loc.T("Set.EnterCode"), async () =>
        {
            var code = PinDialog.Ask(Window.GetWindow(this)!, Loc.T("Set.QuickConnectPrompt"));
            if (code == null || AppState.Api == null) return;
            try { await AppState.Api.AuthorizeQuickConnectAsync(code.Trim()); Dialogs.Info(Loc.T("Set.QuickConnectOk")); }
            catch (Exception ex) { Dialogs.Error(ex.Message); }
        });
        Action(acc, Loc.T("Set.Pin"), AppState.User?.PinHash == null ? Loc.T("Set.PinSet") : Loc.T("Set.PinRemove"), () =>
        {
            if (AppState.User == null) return;
            if (AppState.User.PinHash != null) AppState.User.PinHash = null;
            else
            {
                var pin = PinDialog.Ask(Window.GetWindow(this)!, Loc.T("Set.PinNew"));
                if (pin == null) return;
                AppState.User.PinHash = AppState.HashPin(pin);
            }
            AppState.Store.Save();
            Nav.Go(new SettingsPage());
        }, Loc.T("Set.PinHint"));
        Action(acc, Loc.T("Nav.SwitchUser"), Loc.T("Set.Switch"), AppState.SwitchUser);
        Action(acc, Loc.T("Set.Logout"), Loc.T("Set.LogoutButton"), async () =>
        {
            if (Dialogs.Confirm(Loc.T("Set.LogoutConfirm"))) await AppState.LogoutAsync();
        });

        // Info
        var info = Section(Loc.T("Set.Info"));
        Row(info, $"{Branding.AppName} {JellyfinApi.ClientVersion} · {string.Format(Loc.T("Set.MadeBy"), Branding.Creator)}", new TextBlock { Text = Mpv.IsAvailable() ? "mpv ✓" : "mpv ✗", Foreground = B("Fg3") },
            string.IsNullOrEmpty(Branding.BasedOn) ? null : Branding.BasedOn);
        Row(info, Loc.T("Set.License"), new TextBlock { Text = Loc.T("Set.LicenseText"), Foreground = B("Fg3") });
        Action(info, Loc.T("Set.Source"), Loc.T("Set.Open"), () => Process.Start(new ProcessStartInfo(Branding.Website) { UseShellExecute = true }), Branding.Website);
        Row(info, Loc.T("Set.Plugin"), new TextBlock
        {
            Text = AppState.Plugin != null ? $"Flimmer Companion {AppState.Plugin.Version} ✓" : Loc.T("Set.PluginMissing"),
            Foreground = AppState.Plugin != null ? B("Success") : B("Warning"),
        });
        Action(info, Loc.T("Set.Update"), Loc.T("Set.UpdateCheck"), async () => await Updater.CheckAsync(interactive: true));
        Action(info, Loc.T("Set.Logs"), Loc.T("Set.OpenLogs"), () => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Paths.Logs}\"") { UseShellExecute = true }));
    }

    private void BuildHomeRows(StackPanel into)
    {
        into.Children.Clear();
        var names = new Dictionary<string, string>
        {
            ["libraries"] = Loc.T("Home.MyMedia"), ["resume"] = Loc.T("Home.Resume"), ["nextup"] = Loc.T("Home.NextUp"), ["favorites"] = Loc.T("Home.Favorites"), ["latest"] = Loc.T("Set.HomeLatest"),
        };
        var saved = P.HomeRows.Contains("libraries") ? P.HomeRows : new[] { "libraries" }.Concat(P.HomeRows).ToList();
        var order = saved.Concat(names.Keys).Distinct().Where(names.ContainsKey).ToList();
        for (var i = 0; i < order.Count; i++)
        {
            var key = order[i];
            var idx = i;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var cb = new CheckBox { IsChecked = !P.HiddenHomeRows.Contains(key), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), ToolTip = Loc.T("Set.Visible") };
            cb.Click += (_, _) =>
            {
                if (cb.IsChecked == true) P.HiddenHomeRows.Remove(key); else P.HiddenHomeRows.Add(key);
                SavePrefs();
            };
            var up = new Button { Content = "\uE70E", Style = (Style)FindResource("Icon"), IsEnabled = idx > 0 };
            up.Click += (_, _) => { (order[idx - 1], order[idx]) = (order[idx], order[idx - 1]); P.HomeRows = order; SavePrefs(); BuildHomeRows(into); };
            var down = new Button { Content = "\uE70D", Style = (Style)FindResource("Icon"), IsEnabled = idx < order.Count - 1 };
            down.Click += (_, _) => { (order[idx + 1], order[idx]) = (order[idx], order[idx + 1]); P.HomeRows = order; SavePrefs(); BuildHomeRows(into); };
            buttons.Children.Add(cb);
            buttons.Children.Add(up);
            buttons.Children.Add(down);
            Row(into, names[key], buttons);
        }
    }
}
