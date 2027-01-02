using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Flimmer.Core.Plugins;
using Flimmer.Plugins;
using Flimmer.Views;

namespace Flimmer.Core;

/// <summary>
/// Plugin checks without a server (test/plugin_test.py). The packages come from FLIMMER_TEST_PLUGINS,
/// the catalog from FLIMMER_TEST_CATALOG (a local web server of the test script).
/// </summary>
public static partial class SelfTest
{
    private const string Hallo = "flimmer.beispiel.hallowelt", Schlaf = "flimmer.beispiel.schlaftimer", Farbe = "flimmer.beispiel.farbschema",
        Zufall = "flimmer.beispiel.zufallsreihe", Start = "flimmer.beispiel.eigenestartseite", Xaml = "flimmer.beispiel.xamlseite", Absturz = "flimmer.test.absturz";

    private static string Pkg(string name) => Path.Combine(Environment.GetEnvironmentVariable("FLIMMER_TEST_PLUGINS") ?? "", name);

    private static Color AccentNow() => ((SolidColorBrush)Application.Current.Resources["Accent"]).Color;

    private static bool Throws<T>(Action a) where T : Exception
    {
        try { a(); return false; }
        catch (T) { return true; }
        catch { return false; }
    }

    private static async Task<bool> ThrowsAsync(Func<Task> a, string contains)
    {
        try { await a(); return false; }
        catch (Exception ex) { return ex.Message.Contains(contains, StringComparison.OrdinalIgnoreCase); }
    }

    private static string States() => string.Join(", ", PluginManager.Plugins.Select(p => $"{p.Id}={p.Status}{(p.PendingVersion != null ? "+" + p.PendingVersion : "")}{(p.Problem != null ? " (" + p.Problem + ")" : "")}"));

    /// <summary>First run: install, start, pages, permissions, broken packages, switching off, updates, catalog.</summary>
    private static async Task PluginsAsync()
    {
        var accent = AccentNow();
        Check("empty at start", PluginManager.Plugins.Count == 0, States());

        foreach (var f in new[] { Hallo, Schlaf, Farbe, Start, Xaml })
            Check("install " + f, PluginsPage.InstallFile(Pkg(f + "_1.0.0.flimmer-plugin"), ask: false, source: "test"));
        foreach (var f in new[] { Hallo, Schlaf, Farbe, Start, Xaml })
            Check("running " + f, PluginManager.Find(f)?.Status == PluginStatus.Running, PluginManager.Find(f)?.Problem);

        // what the plugins registered
        var menu = PluginRegistry.Of<PluginRegistry.MenuEntry>();
        Check("menu entries", menu.Any(m => m.Title == "Hallo Welt") && menu.Any(m => m.Title == "Seite aus XAML"), string.Join(", ", menu.Select(m => m.Title)));
        Check("top bar button", PluginRegistry.Of<PluginRegistry.Button>().Any(b => !b.InPlayer && b.Owner == Hallo));
        Check("player button", PluginRegistry.Of<PluginRegistry.Button>().Any(b => b.InPlayer && b.Owner == Schlaf));
        Check("shortcut", PluginRegistry.Of<PluginRegistry.Shortcut>().Any(s => s.Owner == Hallo));
        Check("page replaced", PluginRegistry.ReplacementFor("home")?.Owner == Start);
        Check("hidden", PluginRegistry.IsHidden("menu.podcasts") && PluginRegistry.IsHidden("topbar.cast") && !PluginRegistry.IsHidden("menu.search"));
        Check("text", Loc.T("Nav.Home") == "Kino", Loc.T("Nav.Home"));
        Check("logo", PluginRegistry.Of<PluginRegistry.Logo>().LastOrDefault()?.Text == "KinoAbend");
        Check("colour", AccentNow() == (Color)ColorConverter.ConvertFromString("#E0455C"), AccentNow().ToString());

        // pages of plugins (code and XAML)
        var halloPage = menu.First(m => m.Title == "Hallo Welt").Create();
        Check("code page", halloPage is StackPanel && PluginPage.Wrap(halloPage, "Hallo Welt", Hallo) is PluginPage pp && pp.Owner == Hallo);
        var xamlPage = menu.First(m => m.Title == "Seite aus XAML").Create();
        Check("xaml page", xamlPage is Page xp && xp.FindName("Zaehler")?.GetType().Name == "Zaehler", xamlPage.GetType().FullName);
        Check("xaml page wrap", PluginPage.Wrap(xamlPage, "x", Xaml) == xamlPage && PluginPage.OwnerOf(xamlPage) == Xaml);
        Check("replaced home page", PluginPage.MaybeReplace(new SearchPage()) is SearchPage && PluginPage.ReplacedName(PluginPage.Wrap(new Grid(), "t", Start, "home")) == "home");
        var hallo = PluginManager.Find(Hallo)!;
        Check("settings page", hallo.HasSettingsPage && hallo.Host!.SettingsPage!() is StackPanel);

        // settings of a plugin
        hallo.Host!.Settings.Set("name", "Test");
        Check("settings saved", hallo.Host.Settings.Get<string>("name") == "Test" && File.Exists(Path.Combine(PluginManager.DataRoot, Hallo, "settings.json")));

        // permissions
        Check("no player permission", Throws<PluginPermissionException>(() => hallo.Host.Player.Pause()));
        Check("no server permission", Throws<PluginPermissionException>(() => _ = hallo.Host.Server.UserId));
        Check("player permission", !Throws<Exception>(() => _ = PluginManager.Find(Schlaf)!.Host!.Player.Current));
        Check("server paths", Throws<ArgumentException>(() => HostServer.CheckPath("https://example.org/x")) && Throws<ArgumentException>(() => HostServer.CheckPath("//example.org"))
            && Throws<ArgumentException>(() => HostServer.CheckPath("Items")) && HostServer.CheckPath("/Items?limit=1") == "/Items?limit=1");

        // mistakes inside a plugin do not take Flimmer down
        var before = hallo.ErrorCount;
        PluginManager.Guard(Hallo, "test", () => throw new InvalidOperationException("Testfehler"));
        Check("error caught", hallo.ErrorCount == before + 1 && hallo.LastError?.Contains("Testfehler") == true);

        // broken packages
        Check("package without dll", !PluginsPage.InstallFile(Pkg("kaputt-ohne-dll.flimmer-plugin"), ask: false));
        Check("zip slip", !PluginsPage.InstallFile(Pkg("zipslip.flimmer-plugin"), ask: false) && !File.Exists(Path.Combine(Paths.Root, "boese.txt")));
        Check("api 2.0", !PluginsPage.InstallFile(Pkg("api2.flimmer-plugin"), ask: false));
        Check("api 1.9", !PluginsPage.InstallFile(Pkg("api19.flimmer-plugin"), ask: false));
        Check("bad id", !PluginsPage.InstallFile(Pkg("falsche-id.flimmer-plugin"), ask: false));
        Check("not a zip", !PluginsPage.InstallFile(Pkg("keine-zip.flimmer-plugin"), ask: false));
        Check("nested folder", PluginsPage.InstallFile(Pkg("ordner.flimmer-plugin"), ask: false) && PluginManager.Find("flimmer.test.ordner") is { Status: PluginStatus.Error or PluginStatus.Running });
        var noClass = PluginManager.Find("flimmer.test.ordner");
        Check("no plugin class", noClass?.Status == PluginStatus.Error && noClass.Problem?.Contains("IFlimmerPlugin") == true, noClass?.Problem);

        // switching off and on: everything the plugin added goes away and comes back
        var oldHost = hallo.Host!;
        PluginManager.SetEnabled(hallo, false);
        Check("off", hallo.Status == PluginStatus.Disabled && !PluginRegistry.Of<PluginRegistry.MenuEntry>().Any(m => m.Owner == Hallo) && !PluginRegistry.Of<PluginRegistry.Shortcut>().Any());
        Check("off: host detached", Throws<InvalidOperationException>(() => oldHost.Ui.AddMenuEntry("x", "", () => new Grid())) && PluginRegistry.Of<PluginRegistry.MenuEntry>().All(m => m.Owner != Hallo));
        PluginManager.SetEnabled(hallo, true);
        Check("on again", hallo.Status == PluginStatus.Running && PluginRegistry.Of<PluginRegistry.MenuEntry>().Any(m => m.Owner == Hallo));
        PluginManager.SetEnabled(PluginManager.Find(Farbe)!, false);
        Check("colour back", AccentNow() == accent, AccentNow() + " / " + accent);
        PluginManager.SetEnabled(PluginManager.Find(Start)!, false);
        Check("text back", Loc.T("Nav.Home") != "Kino" && PluginRegistry.ReplacementFor("home") == null && !PluginRegistry.IsHidden("menu.podcasts"));

        // update while running: after a restart
        Check("update installs", PluginsPage.InstallFile(Pkg(Hallo + "_1.0.1.flimmer-plugin"), ask: false));
        Check("update pending", PluginManager.Find(Hallo)?.PendingVersion == "1.0.1" && PluginManager.NeedsRestart && PluginManager.Find(Hallo)?.Status == PluginStatus.Running);

        // remove and install again in the same run
        PluginManager.Uninstall(PluginManager.Find(Schlaf)!);
        Check("removed", PluginManager.Find(Schlaf) == null && !Directory.Exists(Path.Combine(PluginManager.Folder, Schlaf)) && !PluginRegistry.Of<PluginRegistry.Button>().Any(b => b.InPlayer));
        Check("install again", PluginsPage.InstallFile(Pkg(Schlaf + "_1.0.0.flimmer-plugin"), ask: false) && PluginManager.Find(Schlaf)?.PendingVersion != null);

        // catalog (repository)
        var url = Environment.GetEnvironmentVariable("FLIMMER_TEST_CATALOG")!;
        Check("repo url check", PluginCatalog.IsValidUrl(url, out var insecure) && insecure && !PluginCatalog.IsValidUrl("ftp://x/y", out _) && !PluginCatalog.IsValidUrl("katalog.json", out _));
        Check("repo add", PluginCatalog.AddRepository(url) && !PluginCatalog.AddRepository(url));
        var (catalog, errors) = await PluginCatalog.LoadAsync();
        Check("catalog read", catalog.Count == 3 && errors.Count == 0, string.Join(", ", catalog.Select(c => c.Id)) + " " + string.Join(", ", errors.Select(e => e.error)));
        var z = catalog.FirstOrDefault(c => c.Id == Zufall);
        Check("best version", z?.Best?.Version == "1.0.0" && z.Newest?.Version == "2.0.0");
        var pkg = await PluginCatalog.DownloadAsync(z!, z!.Best!);
        Check("catalog install", PluginsPage.InstallPackage(pkg, ask: false, url) && PluginManager.Find(Zufall)?.Status == PluginStatus.Running);
        Check("home row", PluginRegistry.Of<PluginRegistry.HomeRow>().Any(r => r.Owner == Zufall && r.Title == "Zufällig für dich"));
        Check("item actions", PluginRegistry.Of<PluginRegistry.ItemAction>().Count(a => a.Owner == Zufall) == 2);
        var h = catalog.First(c => c.Id == Hallo);
        Check("wrong checksum", await ThrowsAsync(() => PluginCatalog.DownloadAsync(h, h.Best!), "Prüfsumme"));
        var w = catalog.First(c => c.Id == "flimmer.test.falschesid");
        Check("wrong package", await ThrowsAsync(() => PluginCatalog.DownloadAsync(w, w.Best!), "passt nicht"));
        var updates = PluginCatalog.Updates(catalog);
        Check("updates", updates.Count == 1 && updates[0].installed.Id == Hallo && updates[0].version.Version == "1.0.2", string.Join(", ", updates.Select(u => u.installed.Id + " " + u.version.Version)));
        PluginCatalog.CleanDownloads();
        Check("state file", File.Exists(Path.Combine(PluginManager.Folder, "plugins.json")));
        Out.AppendLine("plugins: " + States());
    }

    /// <summary>Second run: updates applied, settings kept, switched-off plugins stay off, development folder.</summary>
    private static Task Plugins2Async()
    {
        Out.AppendLine("plugins: " + States());
        var hallo = PluginManager.Find(Hallo);
        Check("update applied", hallo?.Manifest.Version == "1.0.1" && hallo.PendingVersion == null && hallo.Status == PluginStatus.Running, hallo?.Manifest.Version);
        Check("settings kept", hallo?.Host?.Settings.Get<string>("name") == "Test");
        Check("reinstalled runs", PluginManager.Find(Schlaf)?.Status == PluginStatus.Running);
        Check("off stays off", PluginManager.Find(Farbe)?.Status == PluginStatus.Disabled && PluginManager.Find(Start)?.Status == PluginStatus.Disabled);
        Check("catalog plugin", PluginManager.Find(Zufall)?.Status == PluginStatus.Running);
        Check("repo kept", PluginManager.State.Repositories.Count == 1);
        var x = PluginManager.Find(Xaml);
        Check("development folder", x?.IsDev == true && x.Status == PluginStatus.Running, x?.Folder);
        Check("dev not removable", x != null && Throws<InvalidOperationException>(() => PluginManager.Uninstall(x)));
        Check("no leftovers", !Directory.GetDirectories(PluginManager.Folder).Any(d => Path.GetFileName(d).StartsWith(".tmp") || Path.GetFileName(d).StartsWith(".alt")));
        Check("restart not needed", !PluginManager.NeedsRestart);
        return Task.CompletedTask;
    }

    /// <summary>After the crash: the plugin that was starting is off, the others run.</summary>
    private static Task PluginsCrashAsync()
    {
        Out.AppendLine("plugins: " + States());
        var a = PluginManager.Find(Absturz);
        Check("crash plugin off", a?.Status == PluginStatus.Disabled && a.Problem == Loc.T("Plg.CrashedStart"), a?.Problem);
        Check("crash notice", PluginManager.Notice?.Contains(Absturz) == true, PluginManager.Notice);
        Check("others run", PluginManager.Find(Hallo)?.Status == PluginStatus.Running && PluginManager.Find(Zufall)?.Status == PluginStatus.Running);
        Check("lock gone", !File.Exists(Path.Combine(PluginManager.Folder, ".start")));
        return Task.CompletedTask;
    }

    /// <summary>Started with --ohne-plugins (or after a crash with an empty lock file): nothing starts.</summary>
    private static Task PluginsSafeAsync()
    {
        Out.AppendLine("plugins: " + States());
        Check("safe mode", PluginManager.SafeMode && PluginManager.Plugins.All(p => p.Status != PluginStatus.Running), States());
        Check("safe notice", PluginManager.Notice is { Length: > 0 }, PluginManager.Notice);
        Check("nothing registered", PluginRegistry.Of<PluginRegistry.MenuEntry>().Count == 0);
        Check("still installed", PluginManager.Find(Hallo)?.Status == PluginStatus.SafeMode);
        return Task.CompletedTask;
    }
}
