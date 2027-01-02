using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Flimmer.Plugins;

namespace Flimmer.Core.Plugins;

/// <summary>What plugins added to Flimmer (menu entries, buttons, rows, colours ...). Each entry belongs to one plugin.</summary>
public static class PluginRegistry
{
    public abstract class Reg
    {
        public string Owner { get; init; } = "";
        internal Action? Removed;
    }

    public sealed class MenuEntry : Reg { public string Title = "", Icon = ""; public Func<FrameworkElement> Create = null!; }
    public sealed class Button : Reg { public string Icon = "", ToolTip = ""; public Action<FrameworkElement> Click = null!; public bool InPlayer; }
    public sealed class ItemAction : Reg { public string Title = ""; public Func<MediaItem, Task> Run = null!; public Func<MediaItem, bool>? ShowFor; }
    public sealed class HomeRow : Reg { public string Title = ""; public Func<CancellationToken, Task<IReadOnlyList<string>>> Load = null!; public bool Wide; }
    public sealed class HomeSection : Reg { public Func<FrameworkElement?> Create = null!; public HomePosition Position; }
    public sealed class Shortcut : Reg { public Key Key; public ModifierKeys Modifiers; public Action Run = null!; }
    public sealed class PageReplacement : Reg { public string Page = ""; public Func<FrameworkElement> Create = null!; }
    public sealed class Hidden : Reg { public string Element = ""; }
    public sealed class ColorChange : Reg { public string Name = ""; public Color Color; }
    public sealed class Resources : Reg { public ResourceDictionary Dictionary = null!; }
    public sealed class TextChange : Reg { public string Key = "", Text = ""; }
    public sealed class Logo : Reg { public string? Text; public ImageSource? Image; }
    public sealed class MpvOption : Reg { public string Name = "", Value = ""; }

    private static readonly List<Reg> All = new();
    private static readonly object Gate = new();

    /// <summary>Something was added or removed (type of the entry). Always on the UI thread.</summary>
    public static event Action<Type>? Changed;

    public static readonly string[] ReplaceablePages = { "home", "search", "favorites", "history", "calendar", "podcasts", "sync", "downloads", "stats" };

    public static readonly string[] HideableElements =
    {
        "menu.home", "menu.search", "menu.libraries", "menu.favorites", "menu.history", "menu.calendar", "menu.podcasts", "menu.sync",
        "menu.downloads", "menu.stats", "menu.admin", "topbar.search", "topbar.cast", "topbar.downloads", "home.hero",
    };

    public static readonly string[] ColorNames = { "Accent", "AccentDark", "Teal", "Bg0", "Bg1", "Bg2", "Bg3", "Line", "Fg", "Fg2", "Fg3", "Danger", "Success", "Warning" };

    public static IDisposable Add(Reg reg)
    {
        lock (Gate) All.Add(reg);
        Apply(reg.GetType());
        return new Handle(reg);
    }

    public static List<T> Of<T>() where T : Reg
    {
        lock (Gate) return All.OfType<T>().ToList();
    }

    public static bool IsHidden(string element) => Of<Hidden>().Any(h => h.Element == element);

    public static PageReplacement? ReplacementFor(string page) => Of<PageReplacement>().LastOrDefault(r => r.Page == page);

    /// <summary>Removes everything a plugin registered (when it is switched off or fails).</summary>
    public static void RemoveOwner(string owner)
    {
        List<Reg> gone;
        lock (Gate)
        {
            gone = All.Where(r => r.Owner == owner).ToList();
            All.RemoveAll(r => r.Owner == owner);
        }
        foreach (var t in gone.Select(g => g.GetType()).Distinct()) Apply(t);
        foreach (var g in gone) g.Removed?.Invoke();
    }

    private static void Remove(Reg reg)
    {
        bool removed;
        lock (Gate) removed = All.Remove(reg);
        if (!removed) return;
        Apply(reg.GetType());
        reg.Removed?.Invoke();
    }

    private static void Apply(Type t)
    {
        if (t == typeof(ColorChange)) ApplyColors();
        else if (t == typeof(TextChange)) Loc.SetOverrides(Of<TextChange>().GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Last().Text));
        Changed?.Invoke(t);
    }

    // ------------------------------------------------------------ colours

    private static readonly Dictionary<string, Color> Original = new();

    private static void ApplyColors()
    {
        var res = Application.Current?.Resources;
        if (res == null) return;
        var wanted = Of<ColorChange>().GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.Last().Color);
        foreach (var name in ColorNames)
        {
            if (res[name] is not SolidColorBrush brush) continue;
            if (!Original.ContainsKey(name)) Original[name] = brush.Color;
            var target = wanted.TryGetValue(name, out var c) ? c : Original[name];
            if (brush.Color == target) continue;
            if (!brush.IsFrozen) brush.Color = target;
            else
            {
                // frozen brushes cannot change: the dictionary that holds it gets a new one (pages built later use it)
                var owner = FindOwner(res, name) ?? res;
                owner[name] = new SolidColorBrush(target);
            }
        }
    }

    private static ResourceDictionary? FindOwner(ResourceDictionary d, object key)
    {
        foreach (var m in d.MergedDictionaries)
            if (FindOwner(m, key) is { } found) return found;
        return d.Contains(key) ? d : null;
    }

    public static bool TryParseColor(string text, out Color color)
    {
        color = default;
        try
        {
            if (ColorConverter.ConvertFromString(text.Trim()) is Color c) { color = c; return true; }
        }
        catch (FormatException) { }
        return false;
    }

    private sealed class Handle : IDisposable
    {
        private Reg? _reg;
        public Handle(Reg reg) => _reg = reg;

        public void Dispose()
        {
            var r = Interlocked.Exchange(ref _reg, null);
            if (r == null) return;
            if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) d.Invoke(() => Remove(r));
            else Remove(r);
        }
    }
}
