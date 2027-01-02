using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Flimmer.Core;
using Flimmer.Core.Plugins;

namespace Flimmer.Views;

/// <summary>A page of a plugin. Plugins that give a Page are shown as they are; anything else gets a title above it.</summary>
public sealed class PluginPage : Page
{
    private static readonly ConditionalWeakTable<Page, string> Replaced = new();
    private static readonly ConditionalWeakTable<Page, string> Owners = new();

    public string Owner { get; }
    public string? Replaces { get; }

    private PluginPage(string title, FrameworkElement content, string owner, string? replaces)
    {
        Owner = owner;
        Replaces = replaces;
        Foreground = (Brush)Application.Current.FindResource("Fg");
        var grid = new Grid { Margin = new Thickness(40, 22, 28, 24) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.FindResource("H1") });
        Grid.SetRow(content, 1);
        grid.Children.Add(content);
        Content = grid;
        Title = title;
    }

    public static Page Wrap(FrameworkElement el, string title, string owner, string? replaces = null)
    {
        if (el is Page page)
        {
            Owners.AddOrUpdate(page, owner);
            if (replaces != null) Replaced.AddOrUpdate(page, replaces);
            return page;
        }
        if (el.Parent is Panel old) old.Children.Remove(el); // the plugin gave the same element twice
        return new PluginPage(title, el, owner, replaces);
    }

    /// <summary>Which built-in page a shown page stands for ("home" …), or null.</summary>
    public static string? ReplacedName(object? content) => content switch
    {
        PluginPage pp => pp.Replaces,
        Page p when Replaced.TryGetValue(p, out var n) => n,
        _ => null,
    };

    public static string? OwnerOf(object? content) => content switch
    {
        PluginPage pp => pp.Owner,
        Page p when Owners.TryGetValue(p, out var o) => o,
        _ => null,
    };

    /// <summary>Nav.Go: a built-in page that a plugin replaced becomes the plugin's page.</summary>
    public static Page MaybeReplace(Page page)
    {
        var name = page switch
        {
            HomePage => "home",
            SearchPage => "search",
            LibraryPage { Mode: "favorites" } => "favorites",
            LibraryPage { Mode: "history" } => "history",
            CalendarPage => "calendar",
            PodcastsPage => "podcasts",
            SyncPlayPage => "sync",
            DownloadsPage => "downloads",
            StatsPage => "stats",
            _ => null,
        };
        if (name == null || PluginRegistry.ReplacementFor(name) is not { } r) return page;
        var el = PluginManager.Guard<FrameworkElement?>(r.Owner, "ReplacePage " + name, () => r.Create(), null, tellUser: true);
        return el == null ? page : Wrap(el, Loc.T("Nav." + Capital(name)), r.Owner, name);
    }

    private static string Capital(string s) => s switch
    {
        "sync" => "Sync",
        _ => char.ToUpperInvariant(s[0]) + s[1..],
    };
}

/// <summary>Installed plugins, the catalog of the repositories, and the repository list.</summary>
public sealed class PluginsPage : SimplePage
{
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 4) };
    private readonly StackPanel _content = new();
    private string _tab;
    private CancellationTokenSource? _loadCts;

    public PluginsPage(string tab = "installed") : base(Loc.T("Nav.Plugins"))
    {
        _tab = tab;
        Muted(Loc.T("Plg.Intro"));
        Body.Children.Add(_tabs);
        // left aligned, at most 900 px wide, narrower windows shrink it
        var column = new Grid();
        column.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 900 });
        column.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) });
        column.Children.Add(_content);
        Body.Children.Add(column);
        AllowDrop = true;
        Drop += OnDrop;
        Loaded += (_, _) => { PluginManager.Changed += OnChanged; Show(_tab); };
        Unloaded += (_, _) => { PluginManager.Changed -= OnChanged; _loadCts?.Cancel(); };
    }

    private void OnChanged()
    {
        if (_tab == "installed") Show("installed");
    }

    private void BuildTabs()
    {
        _tabs.Children.Clear();
        foreach (var (key, text) in new[] { ("installed", Loc.T("Plg.TabInstalled")), ("catalog", Loc.T("Plg.TabCatalog")), ("repos", Loc.T("Plg.TabRepos")) })
        {
            var b = new Button
            {
                Content = text, Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(0, 0, 8, 0),
                Style = (Style)FindResource(key == _tab ? "Primary" : "Ghost"),
            };
            var k = key;
            b.Click += (_, _) => Show(k);
            _tabs.Children.Add(b);
        }
    }

    public void Show(string tab)
    {
        _tab = tab;
        _loadCts?.Cancel();
        BuildTabs();
        _content.Children.Clear();
        switch (tab)
        {
            case "catalog": _ = BuildCatalogAsync(); break;
            case "repos": BuildRepos(); break;
            default: BuildInstalled(); break;
        }
    }

    private static TextBlock Text(string text, double size = 14, string brush = "Fg", FontWeight? weight = null) => new()
    {
        Text = text, FontSize = size, Foreground = (Brush)Application.Current.FindResource(brush), TextWrapping = TextWrapping.Wrap,
        FontWeight = weight ?? FontWeights.Normal,
    };

    private Border Notice(string text, string brush)
    {
        var b = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xC8, 0x57)), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 8, 10, 8), Child = Text(text, 13, brush),
        };
        _content.Children.Add(b);
        return b;
    }

    // ------------------------------------------------------------ installed

    private void BuildInstalled()
    {
        if (PluginManager.Notice is { } n) Notice(n, "Warning");
        if (PluginManager.NeedsRestart)
        {
            var dp = new DockPanel();
            var restart = new Button { Content = Loc.T("Plg.Restart"), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(12, 0, 0, 0) };
            restart.Click += (_, _) => App.Restart();
            DockPanel.SetDock(restart, Dock.Right);
            dp.Children.Add(restart);
            dp.Children.Add(Text(Loc.T("Plg.RestartHint"), 13, "Warning"));
            Notice("", "Warning").Child = dp;
        }

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 4) };
        var install = new Button { Content = Loc.T("Plg.Install"), Padding = new Thickness(14, 6, 14, 6), Style = (Style)FindResource("Primary") };
        install.Click += (_, _) => PickFile();
        bar.Children.Add(install);
        bar.Children.Add(new TextBlock { Text = Loc.T("Plg.DropHint"), Style = (Style)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) });
        _content.Children.Add(bar);
        _content.Children.Add(new TextBlock { Text = Loc.T("Plg.Trust"), Style = (Style)FindResource("Muted"), Margin = new Thickness(0, 4, 0, 10), TextWrapping = TextWrapping.Wrap });

        if (PluginManager.Plugins.Count == 0)
            _content.Children.Add(new TextBlock { Text = Loc.T("Plg.None"), Style = (Style)FindResource("Muted"), Margin = new Thickness(0, 10, 0, 0) });
        foreach (var p in PluginManager.Plugins.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
            _content.Children.Add(PluginCard(p));

        var sdk = new StackPanel { Margin = new Thickness(0, 26, 0, 0) };
        sdk.Children.Add(new TextBlock { Text = Loc.T("Plg.Sdk"), Style = (Style)FindResource("H2") });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        row.Children.Add(new TextBlock { Text = Loc.T("Plg.SdkHint"), Style = (Style)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center });
        var open = new Button { Content = Loc.T("Plg.SdkOpen"), Margin = new Thickness(12, 0, 0, 0), Padding = new Thickness(10, 4, 10, 4) };
        open.Click += (_, _) => OpenUrl(Branding.SdkWebsite);
        row.Children.Add(open);
        sdk.Children.Add(row);
        _content.Children.Add(sdk);
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("open url: " + ex.Message); }
    }

    public static string StatusText(LoadedPlugin p) => p.Status switch
    {
        PluginStatus.Running => Loc.T("Plg.StRunning"),
        PluginStatus.Error => Loc.T("Plg.StError"),
        PluginStatus.Incompatible => Loc.T("Plg.StIncompatible"),
        PluginStatus.SafeMode => Loc.T("Plg.StSafeMode"),
        _ => Loc.T("Plg.StDisabled"),
    };

    public static IEnumerable<string> PermissionTexts(IEnumerable<string> perms)
    {
        var list = perms.Select(x => Loc.T("Plg.Perm." + x)).ToList();
        return list.Count == 0 ? new[] { Loc.T("Plg.PermNone") } : list;
    }

    private Border PluginCard(LoadedPlugin p)
    {
        var sp = new StackPanel();
        var head = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(buttons, Dock.Right);
        if (!p.Broken && p.Status != PluginStatus.Incompatible)
        {
            var on = new CheckBox { Content = Loc.T("Plg.On"), IsChecked = p.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            on.Click += (_, _) => PluginManager.SetEnabled(p, on.IsChecked == true);
            buttons.Children.Add(on);
        }
        if (p.HasSettingsPage)
        {
            var set = new Button { Content = Loc.T("Plg.Settings"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 0) };
            set.Click += (_, _) =>
            {
                if (p.Host?.SettingsPage is not { } make) return;
                var el = PluginManager.Guard<FrameworkElement?>(p.Id, "settings page", () => make(), null, tellUser: true);
                if (el != null) Nav.Go(PluginPage.Wrap(el, $"{p.Name} · {Loc.T("Plg.Settings")}", p.Id));
            };
            buttons.Children.Add(set);
        }
        if (!p.IsDev)
        {
            var rm = new Button { Content = Loc.T("Plg.Remove"), Padding = new Thickness(10, 4, 10, 4), Style = (Style)FindResource("Ghost"), Foreground = (Brush)FindResource("Danger") };
            rm.Click += (_, _) =>
            {
                if (!Dialogs.Confirm(string.Format(Loc.T("Plg.RemoveConfirm"), p.Name))) return;
                try { PluginManager.Uninstall(p); }
                catch (Exception ex) { Dialogs.Error(ex.Message); }
            };
            buttons.Children.Add(rm);
        }
        head.Children.Add(buttons);

        var title = new TextBlock { TextWrapping = TextWrapping.Wrap };
        title.Inlines.Add(new System.Windows.Documents.Run(p.Name) { FontSize = 16, FontWeight = FontWeights.SemiBold });
        title.Inlines.Add(new System.Windows.Documents.Run($"  {p.Manifest.Version}") { Foreground = (Brush)FindResource("Fg2") });
        if (!string.IsNullOrWhiteSpace(p.Manifest.Author))
            title.Inlines.Add(new System.Windows.Documents.Run("  " + string.Format(Loc.T("Plg.By"), p.Manifest.Author)) { Foreground = (Brush)FindResource("Fg3") });
        head.Children.Add(title);
        sp.Children.Add(head);

        if (!string.IsNullOrWhiteSpace(p.Manifest.Description)) sp.Children.Add(Text(p.Manifest.Description, 13, "Fg2"));
        var statusBrush = p.Status switch { PluginStatus.Running => "Success", PluginStatus.Error or PluginStatus.Incompatible => "Danger", _ => "Fg3" };
        var status = StatusText(p) + (p.IsDev ? " · " + Loc.T("Plg.StDev") : "") + (p.Problem != null ? " – " + p.Problem : "");
        sp.Children.Add(new TextBlock { Text = status, Foreground = (Brush)FindResource(statusBrush), FontSize = 13, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        if (p.PendingVersion != null) sp.Children.Add(Text(string.Format(Loc.T("Plg.Pending"), p.PendingVersion), 13, "Warning"));
        if (p.LastError != null) sp.Children.Add(Text(string.Format(Loc.T("Plg.LastError"), p.LastError), 12, "Warning"));
        sp.Children.Add(Text(string.Join(" · ", PermissionTexts(p.Manifest.Permissions)), 12, "Fg3"));

        return new Border
        {
            Background = (Brush)FindResource("Bg1"), CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 10, 10), Child = sp,
        };
    }

    private void PickFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = $"{Loc.T("Plg.FileFilter")} (*.flimmer-plugin;*.zip)|*.flimmer-plugin;*.zip" };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) InstallFile(dlg.FileName);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) InstallFile(files[0]);
    }

    /// <summary>Installs a plugin file after asking (also used by the test hook "plugininstall:").</summary>
    public static bool InstallFile(string file, bool ask = true, string? source = null)
    {
        PluginPackage pkg;
        try { pkg = PluginPackage.Open(file); }
        catch (Exception ex)
        {
            Log.Warn($"plugin package {file}: {ex.Message}");
            if (ask) Dialogs.Error(string.Format(Loc.T("Plg.NotAPlugin"), ex.Message));
            return false;
        }
        return InstallPackage(pkg, ask, source);
    }

    public static bool InstallPackage(PluginPackage pkg, bool ask, string? source)
    {
        var m = pkg.Manifest;
        if (ask && !Dialogs.Confirm(InstallQuestion(m.Name, m.Version, m.Author, m.Description, m.Permissions, PluginManager.Find(m.Id)?.Manifest.Version))) return false;
        try
        {
            var (p, restart) = PluginManager.Install(pkg, source);
            var msg = restart ? string.Format(Loc.T("Plg.InstalledRestart"), p.Name, m.Version)
                : p.Status == PluginStatus.Running ? string.Format(Loc.T("Plg.Installed"), p.Name)
                : string.Format(Loc.T("Plg.InstalledOff"), p.Name, p.Problem ?? StatusText(p));
            Log.Info("plugin install: " + msg.Replace('\n', ' '));
            if (ask) Dialogs.Info(msg);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("plugin install", ex);
            if (ask) Dialogs.Error(string.Format(Loc.T("Plg.NotAPlugin"), ex.Message));
            return false;
        }
    }

    public static string InstallQuestion(string name, string version, string author, string description, IEnumerable<string> perms, string? installedVersion)
    {
        var head = installedVersion != null
            ? string.Format(Loc.T("Plg.UpdateQuestion"), name, version, installedVersion)
            : string.Format(Loc.T("Plg.InstallQuestion"), name, version, string.IsNullOrWhiteSpace(author) ? "?" : author);
        var text = head + "\n\n";
        if (!string.IsNullOrWhiteSpace(description)) text += description + "\n\n";
        text += Loc.T("Plg.PermTitle") + "\n" + string.Join("\n", PermissionTexts(perms).Select(t => "• " + t)) + "\n\n" + Loc.T("Plg.Trust");
        return text;
    }

    // ------------------------------------------------------------ catalog

    private async Task BuildCatalogAsync()
    {
        if (!PluginCatalog.Repositories.Any())
        {
            _content.Children.Add(new TextBlock { Text = Loc.T("Plg.CatNoRepos"), Style = (Style)FindResource("Muted"), Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap });
            return;
        }
        var cts = _loadCts = new CancellationTokenSource();
        var loading = new TextBlock { Text = Loc.T("Plg.CatLoading"), Style = (Style)FindResource("Muted"), Margin = new Thickness(0, 10, 0, 0) };
        _content.Children.Add(loading);
        List<CatalogPlugin> list;
        List<(string repo, string error)> errors;
        try { (list, errors) = await PluginCatalog.LoadAsync(cts.Token); }
        catch (OperationCanceledException) { return; }
        if (cts.IsCancellationRequested || _tab != "catalog") return;
        _content.Children.Remove(loading);
        var reload = new Button { Content = Loc.T("Plg.CatReload"), Padding = new Thickness(10, 4, 10, 4), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 8) };
        reload.Click += (_, _) => Show("catalog");
        _content.Children.Add(reload);
        foreach (var (repo, error) in errors) Notice(string.Format(Loc.T("Plg.CatRepoError"), repo, error), "Warning");
        if (list.Count == 0) _content.Children.Add(new TextBlock { Text = Loc.T("Plg.CatEmpty"), Style = (Style)FindResource("Muted") });
        foreach (var c in list) _content.Children.Add(CatalogCard(c));
    }

    private Border CatalogCard(CatalogPlugin c)
    {
        var sp = new StackPanel();
        var head = new DockPanel();
        var installed = PluginManager.Find(c.Id);
        var best = c.Best;
        var action = new Button { Padding = new Thickness(12, 4, 12, 4), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(action, Dock.Right);
        var have = installed != null ? PluginManifest.ParseVersion(installed.PendingVersion ?? installed.Manifest.Version) : null;
        if (best == null) { action.Content = Loc.T("Plg.CatTooNew"); action.IsEnabled = false; }
        else if (installed?.IsDev == true) { action.Content = Loc.T("Plg.StDev"); action.IsEnabled = false; }
        else if (have != null && PluginManifest.ParseVersion(best.Version) <= have) { action.Content = Loc.T("Plg.CatIsInstalled"); action.IsEnabled = false; }
        else
        {
            action.Content = have != null ? string.Format(Loc.T("Plg.CatUpdate"), best.Version) : Loc.T("Plg.CatInstall");
            action.Style = (Style)FindResource("Primary");
            action.Click += async (_, _) =>
            {
                if (!Dialogs.Confirm(InstallQuestion(c.Name, best.Version, c.Author, c.Description, c.Permissions, installed?.Manifest.Version))) return;
                action.IsEnabled = false;
                action.Content = Loc.T("Plg.CatDownloading");
                try
                {
                    var pkg = await PluginCatalog.DownloadAsync(c, best);
                    InstallPackage(pkg, ask: false, c.Repository);
                    var p = PluginManager.Find(c.Id);
                    Dialogs.Info(p?.PendingVersion != null ? string.Format(Loc.T("Plg.InstalledRestart"), c.Name, best.Version)
                        : p?.Status == PluginStatus.Running ? string.Format(Loc.T("Plg.Installed"), c.Name)
                        : string.Format(Loc.T("Plg.InstalledOff"), c.Name, p?.Problem ?? ""));
                }
                catch (Exception ex)
                {
                    Log.Warn($"plugin install from catalog {c.Id}: {ex.Message}");
                    Dialogs.Error(string.Format(Loc.T("Plg.NotAPlugin"), ex.Message));
                }
                finally { PluginCatalog.CleanDownloads(); }
                if (_tab == "catalog") Show("catalog");
            };
        }
        head.Children.Add(action);
        var title = new TextBlock { TextWrapping = TextWrapping.Wrap };
        title.Inlines.Add(new System.Windows.Documents.Run(c.Name) { FontSize = 16, FontWeight = FontWeights.SemiBold });
        title.Inlines.Add(new System.Windows.Documents.Run($"  {(best ?? c.Newest)?.Version}") { Foreground = (Brush)FindResource("Fg2") });
        if (!string.IsNullOrWhiteSpace(c.Author))
            title.Inlines.Add(new System.Windows.Documents.Run("  " + string.Format(Loc.T("Plg.By"), c.Author)) { Foreground = (Brush)FindResource("Fg3") });
        head.Children.Add(title);
        sp.Children.Add(head);
        if (!string.IsNullOrWhiteSpace(c.Description)) sp.Children.Add(Text(c.Description, 13, "Fg2"));
        if (best?.Changelog is { Length: > 0 } cl) sp.Children.Add(Text(string.Format(Loc.T("Plg.CatChangelog"), cl), 12, "Fg3"));
        sp.Children.Add(Text(string.Join(" · ", PermissionTexts(c.Permissions)) + "  ·  " + string.Format(Loc.T("Plg.CatFrom"), c.Repository), 12, "Fg3"));
        return new Border
        {
            Background = (Brush)FindResource("Bg1"), CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 10, 10), Child = sp,
        };
    }

    // ------------------------------------------------------------ repositories

    private void BuildRepos()
    {
        _content.Children.Add(new TextBlock { Text = Loc.T("Plg.RepoHint"), Style = (Style)FindResource("Muted"), Margin = new Thickness(0, 8, 0, 10), TextWrapping = TextWrapping.Wrap });
        var add = new DockPanel { Margin = new Thickness(0, 0, 10, 4) };
        var box = new TextBox { MinWidth = 420, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = Loc.T("Plg.RepoUrlHint") };
        var addBtn = new Button { Content = Loc.T("Plg.RepoAdd"), Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(10, 0, 0, 0), Style = (Style)FindResource("Primary") };
        DockPanel.SetDock(addBtn, Dock.Right);
        add.Children.Add(addBtn);
        add.Children.Add(box);
        _content.Children.Add(new TextBlock { Text = Loc.T("Plg.RepoUrl"), Margin = new Thickness(0, 4, 0, 4) });
        _content.Children.Add(add);
        _content.Children.Add(new TextBlock { Text = Loc.T("Plg.RepoUrlHint"), Style = (Style)FindResource("Muted"), FontSize = 12, Margin = new Thickness(0, 0, 0, 14) });
        addBtn.Click += (_, _) =>
        {
            var url = box.Text.Trim();
            if (!PluginCatalog.IsValidUrl(url, out var insecure)) { Dialogs.Error(Loc.T("Plg.RepoInvalid")); return; }
            if (insecure && !Dialogs.Confirm(Loc.T("Plg.RepoHttp"))) return;
            if (!PluginCatalog.AddRepository(url)) { Dialogs.Info(Loc.T("Plg.RepoExists")); return; }
            Show("repos");
        };

        if (!PluginCatalog.Repositories.Any())
            _content.Children.Add(new TextBlock { Text = Loc.T("Plg.RepoNone"), Style = (Style)FindResource("Muted") });
        foreach (var repo in PluginCatalog.Repositories)
        {
            var dp = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            if (PluginCatalog.BuiltIn.Contains(repo))
            {
                var tag = new TextBlock { Text = Loc.T("Plg.RepoBuiltIn"), Style = (Style)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(tag, Dock.Right);
                dp.Children.Add(tag);
            }
            else
            {
                var rm = new Button { Content = Loc.T("Plg.RepoRemove"), Style = (Style)FindResource("Ghost"), Foreground = (Brush)FindResource("Danger"), Padding = new Thickness(10, 4, 10, 4) };
                var r = repo;
                rm.Click += (_, _) => { PluginCatalog.RemoveRepository(r); Show("repos"); };
                DockPanel.SetDock(rm, Dock.Right);
                dp.Children.Add(rm);
            }
            dp.Children.Add(new TextBlock { Text = repo, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            Card(dp, _content);
        }
    }
}
