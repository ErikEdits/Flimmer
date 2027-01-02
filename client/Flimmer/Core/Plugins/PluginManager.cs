using System.Reflection;
using System.Windows;
using Flimmer.Plugins;

namespace Flimmer.Core.Plugins;

public enum PluginStatus { Running, Disabled, Error, Incompatible, SafeMode, Removed }

/// <summary>One plugin found in the plugins folder (or a development folder).</summary>
public sealed class LoadedPlugin
{
    public PluginManifest Manifest { get; internal set; } = new();
    public string Folder { get; internal set; } = "";
    /// <summary>From FLIMMER_PLUGIN_DEV (a build folder of a plugin developer): cannot be removed here.</summary>
    public bool IsDev { get; internal set; }
    public PluginStatus Status { get; internal set; }
    /// <summary>Why it is not running (German, shown on the plugin page).</summary>
    public string? Problem { get; internal set; }
    /// <summary>Last error while it was running.</summary>
    public string? LastError { get; internal set; }
    public int ErrorCount { get; internal set; }
    /// <summary>A newer version was installed on disk; it runs after a restart (the old one keeps running until then).</summary>
    public string? PendingVersion { get; internal set; }

    internal Assembly? Assembly;
    /// <summary>plugin.json is unusable: cannot be started at all.</summary>
    internal bool Broken;
    internal IFlimmerPlugin? Instance;
    internal PluginHost? Host;

    public string Id => Manifest.Id;
    public string Name => Manifest.Name;
    public bool Enabled => PluginManager.IsEnabled(Id);
    public bool HasSettingsPage => Host?.SettingsPage != null && Status == PluginStatus.Running;
}

public sealed class PluginStateEntry
{
    public bool Enabled { get; set; } = true;
    public string? DisabledReason { get; set; }
    /// <summary>Catalog address the plugin came from (null = installed from a file).</summary>
    public string? Source { get; set; }
    public DateTime InstalledUtc { get; set; }
}

public sealed class PluginStateFile
{
    public Dictionary<string, PluginStateEntry> Plugins { get; set; } = new();
    /// <summary>Catalog addresses the user added (like plugin repositories in Jellyfin).</summary>
    public List<string> Repositories { get; set; } = new();
    /// <summary>Folders that could not be deleted yet (locked files): deleted at the next start.</summary>
    public List<string> PendingDelete { get; set; } = new();
}

/// <summary>Finds, loads, starts, stops, installs and removes plugins.</summary>
public static class PluginManager
{
    public static string Folder => Paths.Ensure(Path.Combine(Paths.Root, "plugins"));
    public static string DataRoot => Path.Combine(Paths.Root, "plugin-data");
    private static string StateFile => Path.Combine(Folder, "plugins.json");
    private static string StartLock => Path.Combine(Folder, ".start");

    private static readonly List<LoadedPlugin> _plugins = new();
    // plugins whose DLL was loaded in this run (a DLL cannot be unloaded: a new version needs a restart)
    private static readonly HashSet<string> _loadedIds = new();
    public static IReadOnlyList<LoadedPlugin> Plugins => _plugins;
    public static PluginStateFile State { get; private set; } = new();

    /// <summary>Plugins are not started this time (start switch, or Flimmer crashed while loading plugins).</summary>
    public static bool SafeMode { get; private set; }
    /// <summary>Shown once on the plugin page (e.g. which plugin made the last start crash).</summary>
    public static string? Notice { get; set; }

    /// <summary>The list or a status changed. Always on the UI thread.</summary>
    public static event Action? Changed;

    public static IEnumerable<PluginHost> RunningHosts => _plugins.Where(p => p.Status == PluginStatus.Running && p.Host != null).Select(p => p.Host!).ToList();

    public static bool IsEnabled(string id) => !State.Plugins.TryGetValue(id, out var e) || e.Enabled;

    public static LoadedPlugin? Find(string id) => _plugins.FirstOrDefault(p => p.Id == id);

    private static void SaveState()
    {
        try { Json.Save(StateFile, State); }
        catch (Exception ex) { Log.Warn("plugins: state not saved: " + ex.Message); }
    }

    private static void RaiseChanged()
    {
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) d.BeginInvoke(() => Changed?.Invoke());
        else Changed?.Invoke();
    }

    // ------------------------------------------------------------ start

    /// <summary>Called once at start, before the main window is built (so plugins can change colours, texts and pages).</summary>
    public static void Init(string[] args)
    {
        State = Json.Load<PluginStateFile>(StateFile) ?? new PluginStateFile();
        foreach (var dir in State.PendingDelete.ToList())
            if (TryDelete(dir)) State.PendingDelete.Remove(dir);

        if (args.Contains("--ohne-plugins") || args.Contains("--no-plugins") || Environment.GetEnvironmentVariable("FLIMMER_NO_PLUGINS") == "1")
        {
            SafeMode = true;
            Notice = Loc.T("Plg.SafeModeSwitch");
        }
        if (File.Exists(StartLock))
        {
            // the last start did not get past the plugins: the one that was starting is switched off
            var crashed = "";
            try { crashed = File.ReadAllText(StartLock).Trim(); } catch { }
            if (crashed.Length > 0)
            {
                var entry = Entry(crashed);
                entry.Enabled = false;
                entry.DisabledReason = Loc.T("Plg.CrashedStart");
                Notice = string.Format(Loc.T("Plg.CrashedNotice"), crashed);
                Log.Warn($"plugins: the last start crashed while starting {crashed}: switched off");
            }
            else
            {
                SafeMode = true;
                Notice = Loc.T("Plg.CrashedUnknown");
                Log.Warn("plugins: the last start crashed while loading plugins: safe mode this time");
            }
            TryDeleteFile(StartLock);
        }
        SaveState();

        Discover();
        foreach (var p in _plugins.Where(p => p.Status == PluginStatus.Disabled && p.Enabled && !SafeMode).ToList())
            StartPlugin(p);
        TryDeleteFile(StartLock);
        var running = _plugins.Count(p => p.Status == PluginStatus.Running);
        if (_plugins.Count > 0) Log.Info($"plugins: {running} of {_plugins.Count} running" + (SafeMode ? " (safe mode)" : ""));

        AppState.OnlineChanged += online => ForEachHost(h => h.RaiseOnlineChanged(online));
        AppState.SessionChanged += () => ForEachHost(h => h.RaiseUserChanged());
        RaiseChanged();
    }

    private static void ForEachHost(Action<PluginHost> a)
    {
        void Run() { foreach (var h in RunningHosts) a(h); }
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) d.BeginInvoke(Run);
        else Run();
    }

    private static PluginStateEntry Entry(string id)
    {
        if (!State.Plugins.TryGetValue(id, out var e)) State.Plugins[id] = e = new PluginStateEntry { InstalledUtc = DateTime.UtcNow };
        return e;
    }

    /// <summary>Reads every plugin folder (nothing is loaded yet).</summary>
    private static void Discover()
    {
        _plugins.Clear();
        var folders = new List<(string dir, bool dev)>();
        var devVar = Environment.GetEnvironmentVariable("FLIMMER_PLUGIN_DEV");
        if (!string.IsNullOrWhiteSpace(devVar))
            foreach (var d in devVar.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (Directory.Exists(d)) folders.Add((Path.GetFullPath(d), true));
                else Log.Warn($"plugins: development folder not found: {d}");
        foreach (var d in Directory.GetDirectories(Folder).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            if (!Path.GetFileName(d).StartsWith('.')) folders.Add((d, false));

        foreach (var (dir, dev) in folders)
        {
            var lp = Read(dir, dev);
            if (lp == null) continue;
            if (_plugins.Any(p => p.Id == lp.Id))
            {
                Log.Warn($"plugins: {lp.Id} exists twice, {dir} is ignored");
                continue;
            }
            _plugins.Add(lp);
        }
    }

    private static LoadedPlugin? Read(string dir, bool dev)
    {
        var lp = new LoadedPlugin { Folder = dir, IsDev = dev, Status = PluginStatus.Disabled };
        try { lp.Manifest = PluginManifest.Load(dir); }
        catch (Exception ex)
        {
            if (!File.Exists(Path.Combine(dir, PluginManifest.FileName))) { Log.Warn($"plugins: no plugin.json in {dir}"); return null; }
            lp.Manifest = new PluginManifest { Id = Path.GetFileName(dir), Name = Path.GetFileName(dir) };
            lp.Status = PluginStatus.Error;
            lp.Broken = true;
            lp.Problem = "plugin.json: " + ex.Message;
            return lp;
        }
        var problems = lp.Manifest.Problems();
        if (problems.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(lp.Manifest.Id)) lp.Manifest.Id = Path.GetFileName(dir);
            if (string.IsNullOrWhiteSpace(lp.Manifest.Name)) lp.Manifest.Name = lp.Manifest.Id;
            lp.Status = PluginStatus.Error;
            lp.Broken = true;
            lp.Problem = "plugin.json: " + string.Join("; ", problems);
        }
        else if (!PluginApi.IsCompatible(lp.Manifest.ApiVersion, out var why))
        {
            lp.Status = PluginStatus.Incompatible;
            lp.Problem = why;
        }
        else if (SafeMode) lp.Status = PluginStatus.SafeMode;
        else if (State.Plugins.TryGetValue(lp.Id, out var e) && !e.Enabled) lp.Problem = e.DisabledReason;
        return lp;
    }

    /// <summary>Loads the DLL (once per run) and calls Start.</summary>
    private static bool StartPlugin(LoadedPlugin p)
    {
        if (p.Status is PluginStatus.Running or PluginStatus.Error or PluginStatus.Incompatible) return p.Status == PluginStatus.Running;
        if (p.Assembly == null && _loadedIds.Contains(p.Id))
        {
            p.PendingVersion ??= p.Manifest.Version; // an older DLL of this plugin is still loaded: after a restart
            RaiseChanged();
            return false;
        }
        try { File.WriteAllText(StartLock, p.Id); } catch { }
        try
        {
            if (p.Assembly == null)
            {
                var ctx = new PluginLoadContext(p.Id, p.Folder);
                p.Assembly = ctx.LoadMain(Path.Combine(p.Folder, p.Manifest.Entry));
                _loadedIds.Add(p.Id);
            }
            Type[] types;
            try { types = p.Assembly.GetTypes(); }
            catch (ReflectionTypeLoadException rtl)
            {
                throw new InvalidOperationException(Loc.T("Plg.WrongFlimmer") + " " + rtl.LoaderExceptions.FirstOrDefault()?.Message);
            }
            var type = types.FirstOrDefault(t => t is { IsClass: true, IsAbstract: false, IsPublic: true } && typeof(IFlimmerPlugin).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null)
                       ?? throw new InvalidOperationException(Loc.T("Plg.NoClass"));
            p.Instance = (IFlimmerPlugin)Activator.CreateInstance(type)!;
            p.Host = new PluginHost(p);
            p.Status = PluginStatus.Running;
            p.Problem = null;
            p.Instance.Start(p.Host);
            Log.Info($"plugin started: {p.Name} {p.Manifest.Version} ({p.Id}){(p.IsDev ? " [development]" : "")}");
            return true;
        }
        catch (Exception ex)
        {
            var inner = ex is TargetInvocationException { InnerException: { } ie } ? ie : ex;
            Log.Error($"plugin {p.Id}: start failed", inner);
            PluginRegistry.RemoveOwner(p.Id);
            try { p.Instance?.Stop(); } catch { }
            p.Host?.Detach();
            p.Instance = null;
            p.Host = null;
            p.Status = PluginStatus.Error;
            p.Problem = string.Format(Loc.T("Plg.StartFailed"), inner.Message);
            return false;
        }
        finally
        {
            TryDeleteFile(StartLock);
            RaiseChanged();
        }
    }

    private static void StopPlugin(LoadedPlugin p, PluginStatus newStatus)
    {
        if (p.Status == PluginStatus.Running)
        {
            try { p.Instance?.Stop(); }
            catch (Exception ex) { Log.Error($"plugin {p.Id}: stop", ex); }
            Log.Info($"plugin stopped: {p.Name} ({p.Id})");
        }
        PluginRegistry.RemoveOwner(p.Id);
        p.Host?.Detach();
        p.Instance = null;
        p.Host = null;
        p.Status = newStatus;
        RaiseChanged();
    }

    /// <summary>At exit.</summary>
    public static void StopAll()
    {
        foreach (var p in _plugins.Where(p => p.Status == PluginStatus.Running).ToList())
        {
            try { p.Instance?.Stop(); }
            catch (Exception ex) { Log.Error($"plugin {p.Id}: stop", ex); }
        }
    }

    public static void SetEnabled(LoadedPlugin p, bool on)
    {
        var e = Entry(p.Id);
        e.Enabled = on;
        e.DisabledReason = null;
        SaveState();
        if (on)
        {
            if (p.Status == PluginStatus.Error && !p.Broken) p.Status = PluginStatus.Disabled; // start failed before: try again
            if (p.Status is PluginStatus.Disabled or PluginStatus.SafeMode) StartPlugin(p);
        }
        else StopPlugin(p, PluginStatus.Disabled);
        RaiseChanged();
    }

    // ------------------------------------------------------------ install / remove

    /// <summary>Installs (or updates) a plugin package. Returns the plugin and whether a restart is needed.</summary>
    public static (LoadedPlugin plugin, bool restart) Install(PluginPackage pkg, string? source)
    {
        var m = pkg.Manifest;
        if (!PluginApi.IsCompatible(m.ApiVersion, out var why)) throw new InvalidDataException(why);
        var existing = Find(m.Id);
        if (existing?.IsDev == true) throw new InvalidOperationException(Loc.T("Plg.DevInstalled"));
        var target = Path.Combine(Folder, m.Id);
        var tmp = Path.Combine(Folder, ".tmp-" + Guid.NewGuid().ToString("N")[..8]);
        pkg.ExtractTo(tmp);
        if (Directory.Exists(target))
        {
            var old = Path.Combine(Folder, ".alt-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.Move(target, old);
            if (!TryDelete(old)) { State.PendingDelete.Add(old); }
        }
        Directory.Move(tmp, target);
        var e = Entry(m.Id);
        e.Source = source;
        e.InstalledUtc = DateTime.UtcNow;
        if (existing == null) e.Enabled = true;
        e.DisabledReason = null;
        SaveState();
        Log.Info($"plugin installed: {m.Name} {m.Version} ({m.Id}) from {source ?? Path.GetFileName(pkg.SourceFile)}");

        // already loaded in this run: the new version runs after a restart (two versions of one DLL cannot run side by side)
        if (existing?.Assembly != null)
        {
            existing.PendingVersion = m.Version;
            RaiseChanged();
            return (existing, true);
        }
        if (existing != null) _plugins.Remove(existing);
        var lp = Read(target, false)!;
        _plugins.Add(lp);
        if (_loadedIds.Contains(lp.Id))
        {
            // removed and installed again in the same run: the old DLL is still loaded
            lp.PendingVersion = m.Version;
            RaiseChanged();
            return (lp, true);
        }
        if (lp.Status == PluginStatus.Disabled && lp.Enabled && !SafeMode) StartPlugin(lp);
        RaiseChanged();
        return (lp, false);
    }

    /// <summary>Stops the plugin and deletes it together with its data (settings).</summary>
    public static void Uninstall(LoadedPlugin p)
    {
        if (p.IsDev) throw new InvalidOperationException(Loc.T("Plg.DevRemove"));
        StopPlugin(p, PluginStatus.Removed);
        _plugins.Remove(p);
        State.Plugins.Remove(p.Id);
        foreach (var dir in new[] { p.Folder, Path.Combine(DataRoot, p.Id) })
            if (Directory.Exists(dir) && !TryDelete(dir)) State.PendingDelete.Add(dir);
        SaveState();
        Log.Info($"plugin removed: {p.Name} ({p.Id})");
        RaiseChanged();
    }

    public static bool NeedsRestart => _plugins.Any(p => p.PendingVersion != null);

    private static bool TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"plugins: could not delete {dir} yet: {ex.Message}");
            return false;
        }
    }

    private static void TryDeleteFile(string file)
    {
        try { if (File.Exists(file)) File.Delete(file); } catch { }
    }

    // ------------------------------------------------------------ errors inside plugin code

    /// <summary>Runs plugin code so that an error there never takes Flimmer down.</summary>
    public static void Guard(string owner, string what, Action run, bool tellUser = false)
    {
        try { run(); }
        catch (Exception ex) { Failed(owner, what, ex, tellUser); }
    }

    public static T Guard<T>(string owner, string what, Func<T> run, T fallback, bool tellUser = false)
    {
        try { return run(); }
        catch (Exception ex) { Failed(owner, what, ex, tellUser); return fallback; }
    }

    public static async Task GuardAsync(string owner, string what, Func<Task> run, bool tellUser = false)
    {
        try { await run(); }
        catch (Exception ex) { Failed(owner, what, ex, tellUser); }
    }

    public static async Task<T> GuardAsync<T>(string owner, string what, Func<Task<T>> run, T fallback)
    {
        try { return await run(); }
        catch (OperationCanceledException) { return fallback; }
        catch (Exception ex) { Failed(owner, what, ex, false); return fallback; }
    }

    private static void Failed(string owner, string what, Exception ex, bool tellUser)
    {
        var p = Find(owner);
        var name = p?.Name ?? owner;
        Log.Error($"plugin {owner}: {what}", ex);
        if (p != null)
        {
            p.ErrorCount++;
            p.LastError = $"{DateTime.Now:HH:mm} {what}: {ex.Message}";
        }
        RaiseChanged();
        if (tellUser) Dialogs.Error(string.Format(Loc.T("Plg.Failed"), name, ex.Message));
    }
}
