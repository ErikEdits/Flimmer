using Flimmer.Plugins;

namespace Absturz;

/// <summary>Beendet Flimmer mitten im Start, so wie ein Plugin, das abstürzt. Prüft das automatische Ausschalten.</summary>
public sealed class AbsturzPlugin : IFlimmerPlugin
{
    public void Start(IFlimmerHost host) => Environment.Exit(99);
    public void Stop() { }
}
