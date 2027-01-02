using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Flimmer.Plugins;
using Flimmer.Views;

namespace Flimmer.Core.Plugins;

/// <summary>What one plugin gets from Flimmer (IFlimmerHost). Each plugin has its own host.</summary>
public sealed class PluginHost : IFlimmerHost
{
    internal readonly LoadedPlugin Plugin;
    private readonly List<IDisposable> _regs = new();
    private bool _detached;

    internal Func<FrameworkElement>? SettingsPage;

    public PluginHost(LoadedPlugin plugin)
    {
        Plugin = plugin;
        Info = plugin.Manifest.ToInfo();
        Log = new HostLog(this);
        Settings = new HostSettings(this);
        Ui = new HostUi(this);
        PlayerImpl = new HostPlayer(this);
        Server = new HostServer(this);
    }

    internal string Id => Plugin.Id;
    internal PluginInfo Info { get; }
    internal HostPlayer PlayerImpl { get; }

    PluginInfo IFlimmerHost.Plugin => Info;
    public string AppName => Branding.AppName;
    public string AppVersion => JellyfinApi.ClientVersion;
    public string ApiVersion => PluginApi.Version;
    public string Language => AppState.Device.Language == "en" ? "en" : "de";
    public string DataFolder => Paths.Ensure(Path.Combine(PluginManager.DataRoot, Id));
    public string PluginFolder => Plugin.Folder;
    public IPluginLog Log { get; }
    public IPluginSettings Settings { get; }
    public IPluginUi Ui { get; }
    public IPluginPlayer Player => PlayerImpl;
    public IPluginServer Server { get; }
    public bool IsOnline => AppState.IsOnline;

    public event Action<bool>? OnlineChanged;
    public event Action? UserChanged;

    public void RunOnUi(Action action)
    {
        var d = Application.Current?.Dispatcher;
        if (d == null) return;
        d.BeginInvoke(() => { if (!_detached) PluginManager.Guard(Id, "RunOnUi", action); });
    }

    internal void RaiseOnlineChanged(bool online)
    {
        if (OnlineChanged is { } h) PluginManager.Guard(Id, "OnlineChanged", () => h(online));
    }

    internal void RaiseUserChanged()
    {
        if (UserChanged is { } h) PluginManager.Guard(Id, "UserChanged", () => h());
    }

    internal void Need(string permission)
    {
        if (!Info.Permissions.Contains(permission)) throw new PluginPermissionException(permission);
    }

    internal void CheckAlive()
    {
        if (_detached) throw new InvalidOperationException("Das Plugin ist ausgeschaltet.");
    }

    internal IDisposable Register(PluginRegistry.Reg reg)
    {
        CheckAlive();
        var h = PluginRegistry.Add(reg);
        _regs.Add(h);
        return h;
    }

    /// <summary>Plugin switched off: nothing of it may run any more.</summary>
    internal void Detach()
    {
        _detached = true;
        OnlineChanged = null;
        UserChanged = null;
        PlayerImpl.Clear();
        SettingsPage = null;
        _regs.Clear(); // the registry itself already removed everything of this plugin
    }

    // ------------------------------------------------------------ helpers shared by the parts

    internal static MediaItem ToMediaItem(BaseItem i) => new()
    {
        Id = i.Id,
        Name = i.Name,
        Type = i.Type,
        SeriesId = i.SeriesId,
        SeriesName = i.SeriesName,
        SeasonNumber = i.ParentIndexNumber,
        EpisodeNumber = i.IndexNumber,
        Year = i.ProductionYear,
        Overview = i.Overview,
        RunTimeSeconds = i.RunTimeTicks is long t ? t / (double)TimeSpan.TicksPerSecond : null,
        IsPlayed = i.IsPlayed,
        IsFavorite = i.UserData?.IsFavorite == true,
        PlayedPercentage = i.UserData?.PlayedPercentage,
        Genres = i.Genres.ToList(),
        ProviderIds = new Dictionary<string, string>(i.ProviderIds),
        IsDownloaded = OfflineStore.Get(i.Id) != null,
    };
}

internal sealed class HostLog : IPluginLog
{
    private readonly PluginHost _h;
    public HostLog(PluginHost h) => _h = h;
    private string P => $"plugin {_h.Id}: ";
    public void Info(string message) => Flimmer.Core.Log.Info(P + message);
    public void Warn(string message) => Flimmer.Core.Log.Warn(P + message);
    public void Error(string message, Exception? exception = null) => Flimmer.Core.Log.Error(P + message, exception);
}

/// <summary>settings.json in the plugin's data folder.</summary>
internal sealed class HostSettings : IPluginSettings
{
    private readonly PluginHost _h;
    private Dictionary<string, JsonElement>? _values;
    private readonly object _gate = new();

    public HostSettings(PluginHost h) => _h = h;

    private string File => Path.Combine(_h.DataFolder, "settings.json");

    private Dictionary<string, JsonElement> Values
    {
        get
        {
            if (_values != null) return _values;
            _values = Json.Load<Dictionary<string, JsonElement>>(File) ?? new();
            return _values;
        }
    }

    public T? Get<T>(string key, T? fallback = default)
    {
        lock (_gate)
        {
            if (!Values.TryGetValue(key, out var v)) return fallback;
            try { return v.Deserialize<T>(Json.Options); }
            catch (Exception ex)
            {
                _h.Log.Warn($"setting {key} not readable as {typeof(T).Name}: {ex.Message}");
                return fallback;
            }
        }
    }

    public void Set<T>(string key, T value)
    {
        lock (_gate)
        {
            Values[key] = JsonSerializer.SerializeToElement(value, Json.Options);
            Json.Save(File, Values);
        }
    }

    public void Remove(string key)
    {
        lock (_gate)
        {
            if (Values.Remove(key)) Json.Save(File, Values);
        }
    }

    public IReadOnlyCollection<string> Keys
    {
        get { lock (_gate) return Values.Keys.ToList(); }
    }
}

internal sealed class HostUi : IPluginUi
{
    private readonly PluginHost _h;
    public HostUi(PluginHost h) => _h = h;
    private string Owner => _h.Id;

    private static void NeedText(string value, string what)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException($"{what} darf nicht leer sein.");
    }

    public IDisposable AddMenuEntry(string title, string icon, Func<FrameworkElement> createPage)
    {
        NeedText(title, "title");
        ArgumentNullException.ThrowIfNull(createPage);
        return _h.Register(new PluginRegistry.MenuEntry { Owner = Owner, Title = title, Icon = icon ?? "", Create = createPage });
    }

    public IDisposable AddTopBarButton(string icon, string toolTip, Action<FrameworkElement> onClick)
    {
        ArgumentNullException.ThrowIfNull(onClick);
        return _h.Register(new PluginRegistry.Button { Owner = Owner, Icon = icon ?? "", ToolTip = toolTip ?? "", Click = onClick });
    }

    public IDisposable AddItemAction(string title, Func<MediaItem, Task> run, Func<MediaItem, bool>? showFor = null)
    {
        NeedText(title, "title");
        ArgumentNullException.ThrowIfNull(run);
        return _h.Register(new PluginRegistry.ItemAction { Owner = Owner, Title = title, Run = run, ShowFor = showFor });
    }

    public IDisposable AddHomeRow(string title, Func<CancellationToken, Task<IReadOnlyList<string>>> loadItemIds, bool wideCards = false)
    {
        NeedText(title, "title");
        ArgumentNullException.ThrowIfNull(loadItemIds);
        return _h.Register(new PluginRegistry.HomeRow { Owner = Owner, Title = title, Load = loadItemIds, Wide = wideCards });
    }

    public IDisposable AddHomeSection(Func<FrameworkElement?> create, HomePosition position = HomePosition.Bottom)
    {
        ArgumentNullException.ThrowIfNull(create);
        return _h.Register(new PluginRegistry.HomeSection { Owner = Owner, Create = create, Position = position });
    }

    public IDisposable AddPlayerButton(string icon, string toolTip, Action<FrameworkElement> onClick)
    {
        ArgumentNullException.ThrowIfNull(onClick);
        return _h.Register(new PluginRegistry.Button { Owner = Owner, Icon = icon ?? "", ToolTip = toolTip ?? "", Click = onClick, InPlayer = true });
    }

    public IDisposable AddShortcut(Key key, ModifierKeys modifiers, Action run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return _h.Register(new PluginRegistry.Shortcut { Owner = Owner, Key = key, Modifiers = modifiers, Run = run });
    }

    public IDisposable ReplacePage(string page, Func<FrameworkElement> create)
    {
        if (!PluginRegistry.ReplaceablePages.Contains(page))
            throw new ArgumentException($"Die Seite \"{page}\" lässt sich nicht ersetzen. Möglich: {string.Join(", ", PluginRegistry.ReplaceablePages)}");
        ArgumentNullException.ThrowIfNull(create);
        return _h.Register(new PluginRegistry.PageReplacement { Owner = Owner, Page = page, Create = create });
    }

    public IDisposable Hide(string element)
    {
        if (!PluginRegistry.HideableElements.Contains(element))
            throw new ArgumentException($"\"{element}\" lässt sich nicht ausblenden. Möglich: {string.Join(", ", PluginRegistry.HideableElements)}");
        return _h.Register(new PluginRegistry.Hidden { Owner = Owner, Element = element });
    }

    public IDisposable SetColor(string name, string color)
    {
        if (!PluginRegistry.ColorNames.Contains(name))
            throw new ArgumentException($"Unbekannte Farbe \"{name}\". Möglich: {string.Join(", ", PluginRegistry.ColorNames)}");
        if (!PluginRegistry.TryParseColor(color ?? "", out var c)) throw new ArgumentException($"\"{color}\" ist keine Farbe (z. B. \"#3D7BFF\").");
        return _h.Register(new PluginRegistry.ColorChange { Owner = Owner, Name = name, Color = c });
    }

    public IDisposable AddResources(ResourceDictionary resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        var merged = Application.Current.Resources.MergedDictionaries;
        var reg = new PluginRegistry.Resources { Owner = Owner, Dictionary = resources };
        reg.Removed = () => merged.Remove(resources);
        var handle = _h.Register(reg);
        merged.Add(resources);
        return handle;
    }

    public IDisposable SetText(string key, string text)
    {
        NeedText(key, "key");
        return _h.Register(new PluginRegistry.TextChange { Owner = Owner, Key = key, Text = text ?? "" });
    }

    public string GetText(string key) => Loc.T(key);

    public IDisposable SetLogo(string? text, ImageSource? image) =>
        _h.Register(new PluginRegistry.Logo { Owner = Owner, Text = text, Image = image });

    public IDisposable SetSettingsPage(Func<FrameworkElement> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        _h.CheckAlive();
        _h.SettingsPage = create;
        return new Undo(() => { if (_h.SettingsPage == create) _h.SettingsPage = null; });
    }

    public void Notify(string title, string text) => App.Tray?.Notify(title, text);

    public void ShowMessage(string text) => Dialogs.Info(text);

    public bool Confirm(string text) => Dialogs.Confirm(text);

    public void OpenPage(FrameworkElement page, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        Nav.Go(PluginPage.Wrap(page, title ?? _h.Info.Name, Owner));
    }

    public async Task OpenItemAsync(string itemId)
    {
        var item = await LoadItemAsync(itemId);
        Nav.Open(item);
    }

    public async Task PlayItemAsync(string itemId, bool fromStart = false)
    {
        var item = await LoadItemAsync(itemId);
        Nav.Play(item, fromStart);
    }

    private static async Task<BaseItem> LoadItemAsync(string id)
    {
        if (AppState.IsOnline && AppState.Api != null) return await AppState.Api.GetItemAsync(id);
        return OfflineStore.Get(id)?.Item ?? throw new InvalidOperationException("Der Titel ist offline nicht verfügbar.");
    }

    public void GoBack() => Nav.Back();

    public Window MainWindow => Application.Current.MainWindow;

    private sealed class Undo : IDisposable
    {
        private Action? _a;
        public Undo(Action a) => _a = a;
        public void Dispose() { Interlocked.Exchange(ref _a, null)?.Invoke(); }
    }
}

internal sealed class HostPlayer : IPluginPlayer
{
    private readonly PluginHost _h;
    public HostPlayer(PluginHost h) => _h = h;

    private Action<PlaybackInfo>? _started, _progress, _stopped;

    public event Action<PlaybackInfo>? Started { add { _h.Need(Permissions.Player); _started += value; } remove => _started -= value; }
    public event Action<PlaybackInfo>? Progress { add { _h.Need(Permissions.Player); _progress += value; } remove => _progress -= value; }
    public event Action<PlaybackInfo>? Stopped { add { _h.Need(Permissions.Player); _stopped += value; } remove => _stopped -= value; }

    internal void Clear() { _started = _progress = _stopped = null; }

    internal void Raise(string kind, PlaybackInfo info)
    {
        var h = kind switch { "start" => _started, "progress" => _progress, _ => _stopped };
        if (h != null) PluginManager.Guard(_h.Id, "Player." + kind, () => h(info));
    }

    public PlaybackInfo? Current
    {
        get { _h.Need(Permissions.Player); return PluginPlayback.Current; }
    }

    public IDisposable SetMpvOption(string name, string value)
    {
        _h.Need(Permissions.Player);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("name darf nicht leer sein.");
        // options that would break Flimmer's own video window or input handling
        if (name is "wid" or "input-default-bindings" or "input-vo-keyboard" or "idle" or "keep-open" or "terminal")
            throw new ArgumentException($"Die mpv-Option \"{name}\" braucht Flimmer selbst.");
        return _h.Register(new PluginRegistry.MpvOption { Owner = _h.Id, Name = name, Value = value ?? "" });
    }

    private static Player.PlayerView? View => Player.PlayerLauncher.Current;

    public bool Command(params string[] args)
    {
        _h.Need(Permissions.Player);
        if (args == null || args.Length == 0 || View is not { } v) return false;
        return v.PluginCommand(args);
    }

    public string? GetProperty(string name)
    {
        _h.Need(Permissions.Player);
        return View?.PluginGet(name);
    }

    public bool SetProperty(string name, string value)
    {
        _h.Need(Permissions.Player);
        return View?.PluginSet(name, value) == true;
    }

    public void Pause() { _h.Need(Permissions.Player); View?.PluginPause(true); }
    public void Resume() { _h.Need(Permissions.Player); View?.PluginPause(false); }
    public void Close() { _h.Need(Permissions.Player); View?.Close(); }
    public void ShowText(string text) { _h.Need(Permissions.Player); View?.PluginOsd(text); }
}

/// <summary>Playback events from the video player to the plugins that may see them.</summary>
public static class PluginPlayback
{
    public static PlaybackInfo? Current { get; private set; }

    public static void Raise(string kind, BaseItem item, double pos, double dur, bool paused, bool live, bool local, bool finished = false)
    {
        var info = new PlaybackInfo
        {
            Item = PluginHost.ToMediaItem(item), PositionSeconds = pos, DurationSeconds = dur, IsPaused = paused,
            IsLive = live, IsLocalFile = local, Finished = finished,
        };
        Current = kind == "stop" ? null : info;
        foreach (var h in PluginManager.RunningHosts)
            if (h.Info.Permissions.Contains(Permissions.Player)) h.PlayerImpl.Raise(kind, info);
    }
}

internal sealed class HostServer : IPluginServer
{
    private readonly PluginHost _h;
    public HostServer(PluginHost h) => _h = h;

    private JellyfinApi Api()
    {
        _h.Need(Permissions.Server);
        if (!AppState.IsOnline || AppState.Api == null) throw new InvalidOperationException("Flimmer ist gerade nicht mit dem Server verbunden.");
        return AppState.Api;
    }

    /// <summary>Only paths on the own server: the login never leaves it.</summary>
    internal static string CheckPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path[0] != '/' || path.StartsWith("//") || path.Contains("://") || path.Contains('\\') || path.Any(char.IsControl) || path.Contains(' '))
            throw new ArgumentException($"\"{path}\" ist kein Pfad auf dem Server (muss mit / anfangen, ohne Leerzeichen, z. B. \"/Items?searchTerm=Film\").");
        return path;
    }

    public string? ServerName { get { _h.Need(Permissions.Server); return AppState.Server?.Name; } }
    public string? UserName { get { _h.Need(Permissions.Server); return AppState.User?.Name; } }
    public string? UserId { get { _h.Need(Permissions.Server); return AppState.User?.Id; } }
    public bool IsAdmin { get { _h.Need(Permissions.Server); return AppState.IsAdmin; } }

    public Task<string> GetAsync(string path, CancellationToken ct = default) => Api().GetStringAsync(CheckPath(path), ct);

    public Task<string> PostAsync(string path, string? json = null, CancellationToken ct = default)
    {
        var api = Api();
        JsonNode? body = string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json);
        return api.PostStringAsync(CheckPath(path), body, ct);
    }

    public Task DeleteAsync(string path, CancellationToken ct = default) => Api().DeleteAsync(CheckPath(path), ct);

    public async Task<MediaItem?> GetItemAsync(string itemId, CancellationToken ct = default)
    {
        var api = Api();
        try { return PluginHost.ToMediaItem(await api.GetItemAsync(itemId, ct)); }
        catch (ApiException) { return null; }
    }

    public async Task<IReadOnlyList<MediaItem>> SearchAsync(string text, CancellationToken ct = default)
    {
        var api = Api();
        return (await api.SearchAsync(text, ct)).Select(PluginHost.ToMediaItem).ToList();
    }
}
