namespace Flimmer.Plugins;

/// <summary>
/// Version der Plugin-Schnittstelle. Ein Plugin nennt in seiner plugin.json unter "apiVersion",
/// für welche Version es gebaut ist. Flimmer lädt es, wenn die Hauptzahl gleich ist und die
/// zweite Zahl nicht größer als die eigene (ein Plugin für 1.0 läuft also auch mit 1.2, aber nicht mit 2.0).
/// </summary>
public static class PluginApi
{
    /// <summary>Hauptzahl. Ändert sich nur, wenn alte Plugins nicht mehr laufen würden.</summary>
    public const int Major = 1;

    /// <summary>Zweite Zahl. Steigt, wenn neue Funktionen dazukommen.</summary>
    public const int Minor = 0;

    /// <summary>Die Version als Text, zum Beispiel "1.0".</summary>
    public static string Version => $"{Major}.{Minor}";

    /// <summary>Prüft, ob ein Plugin mit der angegebenen apiVersion (z. B. "1.0") zu dieser Schnittstelle passt.</summary>
    public static bool IsCompatible(string? apiVersion, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(apiVersion) || !System.Version.TryParse(apiVersion.Contains('.') ? apiVersion : apiVersion + ".0", out var v))
        {
            reason = $"apiVersion \"{apiVersion}\" ist keine gültige Version";
            return false;
        }
        if (v.Major != Major)
        {
            reason = $"Das Plugin braucht die Schnittstelle {v.Major}.x, Flimmer hat {Version}";
            return false;
        }
        if (v.Minor > Minor)
        {
            reason = $"Das Plugin braucht die Schnittstelle {v.Major}.{v.Minor}, Flimmer hat erst {Version}. Bitte Flimmer aktualisieren.";
            return false;
        }
        return true;
    }
}

/// <summary>
/// Jedes Plugin hat genau eine öffentliche Klasse, die diese Schnittstelle umsetzt.
/// Flimmer erzeugt sie beim Start (mit einem Konstruktor ohne Parameter) und ruft dann <see cref="Start"/> auf.
/// </summary>
public interface IFlimmerPlugin
{
    /// <summary>
    /// Wird einmal beim Start aufgerufen, noch bevor das Hauptfenster aufgebaut wird, und wenn das
    /// Plugin später eingeschaltet wird. Hier meldet das Plugin Seiten, Knöpfe, Farben usw. an.
    /// Läuft im UI-Thread. Dauert etwas länger (z. B. Netz), das bitte in einem eigenen Task machen.
    /// </summary>
    void Start(IFlimmerHost host);

    /// <summary>
    /// Wird beim Beenden von Flimmer und beim Ausschalten des Plugins aufgerufen.
    /// Alles, was das Plugin über <see cref="IFlimmerHost"/> angemeldet hat, entfernt Flimmer selbst.
    /// Eigene Timer, Tasks und Verbindungen muss das Plugin hier beenden.
    /// </summary>
    void Stop();
}
