using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace Flimmer.Core.Plugins;

/// <summary>
/// Own load context per plugin. Assemblies are read into memory (the files stay unlocked, so a plugin can be removed
/// or updated on disk while Flimmer runs). Everything Flimmer itself ships (framework, WPF, Flimmer.Plugins, SharpCompress,
/// WebView2 ...) comes from Flimmer, so types like FrameworkElement and IFlimmerPlugin are the same on both sides.
/// </summary>
public sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly string _folder;
    private static readonly HashSet<string> Shared = BuildShared();

    // WPF (XAML, BAML, pack URIs) sometimes asks the default context for a plugin assembly by name. This answers it.
    private static readonly ConcurrentDictionary<string, Assembly> Loaded = new(StringComparer.OrdinalIgnoreCase);

    static PluginLoadContext()
    {
        Default.Resolving += (_, name) => name.Name != null && Loaded.TryGetValue(name.Name, out var a) ? a : null;
    }

    public PluginLoadContext(string id, string folder) : base("plugin:" + id, isCollectible: false) => _folder = folder;

    private static HashSet<string> BuildShared()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Flimmer", "Flimmer.Plugins" };
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
            foreach (var p in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                set.Add(Path.GetFileNameWithoutExtension(p));
        return set;
    }

    public Assembly LoadMain(string dllPath) => LoadFile(dllPath);

    private Assembly LoadFile(string dllPath)
    {
        var pdb = Path.ChangeExtension(dllPath, ".pdb");
        using var dll = new MemoryStream(File.ReadAllBytes(dllPath));
        if (File.Exists(pdb))
        {
            using var sym = new MemoryStream(File.ReadAllBytes(pdb));
            return Remember(LoadFromStream(dll, sym));
        }
        return Remember(LoadFromStream(dll));
    }

    private static Assembly Remember(Assembly a)
    {
        if (a.GetName().Name is { } n) Loaded.TryAdd(n, a);
        return a;
    }

    protected override Assembly? Load(AssemblyName name)
    {
        if (name.Name == null || Shared.Contains(name.Name)) return null; // from Flimmer
        foreach (var candidate in new[] { Path.Combine(_folder, name.Name + ".dll"), Path.Combine(_folder, "lib", name.Name + ".dll") })
            if (File.Exists(candidate)) return LoadFile(candidate);
        return null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var file = unmanagedDllName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? unmanagedDllName : unmanagedDllName + ".dll";
        var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";
        foreach (var candidate in new[] { Path.Combine(_folder, file), Path.Combine(_folder, "runtimes", arch, "native", file) })
            if (File.Exists(candidate)) return LoadUnmanagedDllFromPath(candidate);
        return IntPtr.Zero;
    }
}
