using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Flimmer.Plugins;

/// <summary>
/// Alles, was Flimmer einem Plugin anbietet. Jedes Plugin bekommt sein eigenes Objekt.
/// Alle Methoden, die etwas anmelden (Seite, Knopf, Farbe ...), geben ein <see cref="IDisposable"/> zurück.
/// Dispose() nimmt die Anmeldung wieder weg. Beim Ausschalten des Plugins passiert das von selbst.
/// </summary>
public interface IFlimmerHost
{
    /// <summary>Angaben aus der plugin.json dieses Plugins.</summary>
    PluginInfo Plugin { get; }

    /// <summary>Name des Programms, normalerweise "Flimmer".</summary>
    string AppName { get; }

    /// <summary>Version von Flimmer, zum Beispiel "0.4.0".</summary>
    string AppVersion { get; }

    /// <summary>Version der Plugin-Schnittstelle, zum Beispiel "1.0".</summary>
    string ApiVersion { get; }

    /// <summary>Sprache der Oberfläche: "de" oder "en".</summary>
    string Language { get; }

    /// <summary>Eigener Ordner für Dateien des Plugins. Bleibt bei Updates erhalten, wird beim Entfernen gelöscht.</summary>
    string DataFolder { get; }

    /// <summary>Ordner, in dem das Plugin installiert ist (nur lesen, wird bei Updates ersetzt).</summary>
    string PluginFolder { get; }

    /// <summary>Schreibt in das Flimmer-Protokoll (Einstellungen → Info → Protokolle), mit dem Namen des Plugins davor.</summary>
    IPluginLog Log { get; }

    /// <summary>Einfacher Speicher für Einstellungen des Plugins.</summary>
    IPluginSettings Settings { get; }

    /// <summary>Oberfläche: Seiten, Knöpfe, Farben, Texte ...</summary>
    IPluginUi Ui { get; }

    /// <summary>Video-Player. Braucht die Berechtigung "player".</summary>
    IPluginPlayer Player { get; }

    /// <summary>Jellyfin-Server mit dem Konto des Nutzers. Braucht die Berechtigung "server".</summary>
    IPluginServer Server { get; }

    /// <summary>true, wenn Flimmer gerade mit dem Server verbunden ist.</summary>
    bool IsOnline { get; }

    /// <summary>Die Verbindung zum Server ist da (true) oder weg (false). Kommt im UI-Thread.</summary>
    event Action<bool>? OnlineChanged;

    /// <summary>Ein anderer Nutzer hat sich angemeldet oder der Nutzer hat sich abgemeldet. Kommt im UI-Thread.</summary>
    event Action? UserChanged;

    /// <summary>Führt etwas im UI-Thread aus (für Code, der in einem eigenen Task läuft).</summary>
    void RunOnUi(Action action);
}

/// <summary>Protokoll des Plugins.</summary>
public interface IPluginLog
{
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? exception = null);
}

/// <summary>
/// Einstellungen des Plugins. Sie liegen als JSON im <see cref="IFlimmerHost.DataFolder"/> und bleiben bei Updates erhalten.
/// Werte werden mit System.Text.Json gespeichert, also gehen Zahlen, Texte, Listen und eigene Klassen.
/// </summary>
public interface IPluginSettings
{
    T? Get<T>(string key, T? fallback = default);
    void Set<T>(string key, T value);
    void Remove(string key);
    IReadOnlyCollection<string> Keys { get; }
}

/// <summary>
/// Die Oberfläche von Flimmer. Damit lässt sich fast alles umbauen: eigene Seiten, Knöpfe, Reihen, Farben,
/// Texte, Logo, ganze Seiten ersetzen und Teile ausblenden. Alle Methoden nur im UI-Thread aufrufen.
/// </summary>
public interface IPluginUi
{
    /// <summary>
    /// Neuer Eintrag im Menü links unter „Plugins“. <paramref name="icon"/> ist ein Zeichen aus der Schrift
    /// „Segoe Fluent Icons“, zum Beispiel "\uE8B2" (Film). <paramref name="createPage"/> baut die Seite bei jedem Öffnen neu.
    /// Eine <see cref="System.Windows.Controls.Page"/> wird direkt gezeigt, jedes andere Element in einer Seite mit Überschrift.
    /// </summary>
    IDisposable AddMenuEntry(string title, string icon, Func<FrameworkElement> createPage);

    /// <summary>Neuer Knopf oben in der Leiste (neben Suche und Downloads). Der Knopf selbst wird an <paramref name="onClick"/> übergeben, z. B. für ein Aufklappmenü.</summary>
    IDisposable AddTopBarButton(string icon, string toolTip, Action<FrameworkElement> onClick);

    /// <summary>Neuer Punkt im Rechtsklick-Menü von Filmen, Serien, Folgen, Musik ... <paramref name="showFor"/> entscheidet, bei welchen Titeln er erscheint (null = bei allen).</summary>
    IDisposable AddItemAction(string title, Func<MediaItem, Task> run, Func<MediaItem, bool>? showFor = null);

    /// <summary>
    /// Neue Reihe auf der Startseite mit den normalen Flimmer-Karten. <paramref name="loadItemIds"/> liefert die
    /// Jellyfin-IDs der Titel (die Reihe braucht also meistens die Berechtigung "server", um IDs zu finden).
    /// Die Reihe erscheint nur, wenn Flimmer online ist und die Liste nicht leer ist.
    /// </summary>
    IDisposable AddHomeRow(string title, Func<CancellationToken, Task<IReadOnlyList<string>>> loadItemIds, bool wideCards = false);

    /// <summary>Eigener Bereich auf der Startseite, ganz frei gestaltet. Gibt <paramref name="create"/> null zurück, wird nichts gezeigt.</summary>
    IDisposable AddHomeSection(Func<FrameworkElement?> create, HomePosition position = HomePosition.Bottom);

    /// <summary>Neuer Knopf in der Leiste des Video-Players (neben Audio und Untertitel).</summary>
    IDisposable AddPlayerButton(string icon, string toolTip, Action<FrameworkElement> onClick);

    /// <summary>Tastenkürzel im Hauptfenster (nicht im laufenden Video, dort gelten die Player-Tasten).</summary>
    IDisposable AddShortcut(Key key, ModifierKeys modifiers, Action run);

    /// <summary>
    /// Ersetzt eine eingebaute Seite durch eine eigene. Namen: "home", "search", "favorites", "history", "calendar",
    /// "podcasts", "sync", "downloads", "stats". Die Einstellungen und die Plugin-Seite lassen sich nicht ersetzen,
    /// damit man ein Plugin immer wieder ausschalten kann.
    /// </summary>
    IDisposable ReplacePage(string page, Func<FrameworkElement> create);

    /// <summary>
    /// Blendet einen Teil von Flimmer aus. Menü links: "menu.home", "menu.search", "menu.libraries", "menu.favorites",
    /// "menu.history", "menu.calendar", "menu.podcasts", "menu.sync", "menu.downloads", "menu.stats", "menu.admin".
    /// Leiste oben: "topbar.search", "topbar.cast", "topbar.downloads". Startseite: "home.hero" (großes Bild oben).
    /// </summary>
    IDisposable Hide(string element);

    /// <summary>
    /// Ändert eine Farbe. Namen: "Accent", "AccentDark", "Teal", "Bg0" (Hintergrund) bis "Bg3", "Line", "Fg" (Schrift),
    /// "Fg2", "Fg3", "Danger", "Success", "Warning". <paramref name="color"/> als "#RRGGBB" oder "#AARRGGBB".
    /// </summary>
    IDisposable SetColor(string name, string color);

    /// <summary>Fügt eigene WPF-Ressourcen hinzu (Stile, Vorlagen, Pinsel). Gleichnamige Einträge von Flimmer werden damit überschrieben.</summary>
    IDisposable AddResources(ResourceDictionary resources);

    /// <summary>
    /// Ersetzt einen Text der Oberfläche. Die Schlüssel stehen in client/Flimmer/Core/Loc*.cs im Flimmer-Repo,
    /// zum Beispiel "Nav.Home" für „Startseite“. Seiten, die schon offen sind, zeigen den neuen Text nach dem nächsten Öffnen.
    /// </summary>
    IDisposable SetText(string key, string text);

    /// <summary>Liest einen Text der Oberfläche in der aktuellen Sprache.</summary>
    string GetText(string key);

    /// <summary>Ändert Schriftzug und Bild oben links. null lässt den Teil unverändert.</summary>
    IDisposable SetLogo(string? text, ImageSource? image);

    /// <summary>
    /// Eigene Einstellungsseite. Sie öffnet sich über den Knopf „Einstellungen“ beim Plugin auf der Seite
    /// „Plugins“. Die Werte speichert das Plugin selbst, am einfachsten mit <see cref="IFlimmerHost.Settings"/>.
    /// </summary>
    IDisposable SetSettingsPage(Func<FrameworkElement> create);

    /// <summary>Kleine Meldung unten rechts in Windows.</summary>
    void Notify(string title, string text);

    /// <summary>Meldung mit OK-Knopf.</summary>
    void ShowMessage(string text);

    /// <summary>Frage mit Ja/Nein. true = Ja.</summary>
    bool Confirm(string text);

    /// <summary>Öffnet eine eigene Seite (wie <see cref="AddMenuEntry"/>, nur ohne Menüeintrag).</summary>
    void OpenPage(FrameworkElement page, string? title = null);

    /// <summary>Öffnet die Detailseite eines Titels.</summary>
    Task OpenItemAsync(string itemId);

    /// <summary>Spielt einen Titel ab (Film, Folge, Musik ...).</summary>
    Task PlayItemAsync(string itemId, bool fromStart = false);

    /// <summary>Eine Seite zurück.</summary>
    void GoBack();

    /// <summary>
    /// Das Hauptfenster von Flimmer, für alles, was die Schnittstelle nicht abdeckt. Achtung: Der Aufbau des Fensters
    /// kann sich in jeder Flimmer-Version ändern. Was darüber gebaut wird, kann nach einem Update brechen.
    /// </summary>
    Window MainWindow { get; }
}

/// <summary>Wo ein eigener Bereich auf der Startseite erscheint.</summary>
public enum HomePosition
{
    /// <summary>Ganz oben, vor „Meine Medien“.</summary>
    Top,
    /// <summary>Ganz unten, nach allen Reihen.</summary>
    Bottom,
}

/// <summary>
/// Der Video-Player (Filme, Folgen, Live-TV; nicht Musik). Alles hier braucht die Berechtigung "player".
/// Die Ereignisse kommen im UI-Thread.
/// </summary>
public interface IPluginPlayer
{
    /// <summary>Ein Video hat angefangen zu spielen.</summary>
    event Action<PlaybackInfo>? Started;

    /// <summary>Etwa alle 10 Sekunden während der Wiedergabe und bei Pause/Weiter.</summary>
    event Action<PlaybackInfo>? Progress;

    /// <summary>Ein Video ist zu Ende oder wurde geschlossen. <see cref="PlaybackInfo.Finished"/> sagt, ob es ganz gesehen wurde.</summary>
    event Action<PlaybackInfo>? Stopped;

    /// <summary>Was gerade läuft, oder null.</summary>
    PlaybackInfo? Current { get; }

    /// <summary>
    /// Setzt eine mpv-Option für jedes Video, das ab jetzt startet (z. B. "deband" = "yes" oder "glsl-shaders" = Pfad).
    /// Liste aller Optionen: https://mpv.io/manual/stable/#options
    /// </summary>
    IDisposable SetMpvOption(string name, string value);

    /// <summary>Schickt einen mpv-Befehl an das laufende Video, z. B. ("seek", "30"). false, wenn kein Video läuft.</summary>
    bool Command(params string[] args);

    /// <summary>Liest eine mpv-Eigenschaft des laufenden Videos, z. B. "video-params/w". null, wenn kein Video läuft.</summary>
    string? GetProperty(string name);

    /// <summary>Setzt eine mpv-Eigenschaft des laufenden Videos. false, wenn kein Video läuft.</summary>
    bool SetProperty(string name, string value);

    void Pause();
    void Resume();

    /// <summary>Schließt den Player (wie der X-Knopf).</summary>
    void Close();

    /// <summary>Kurzer Text mitten im Bild, wie bei Lautstärke oder Geschwindigkeit.</summary>
    void ShowText(string text);
}

/// <summary>
/// Zugriff auf den Jellyfin-Server mit dem angemeldeten Konto. Braucht die Berechtigung "server".
/// Pfade sind immer relativ zum Server und fangen mit "/" an, zum Beispiel "/Items?searchTerm=One%20Piece".
/// Die Anmeldung hängt Flimmer selbst an. Das Plugin bekommt den Zugangsschlüssel nie zu sehen.
/// API-Beschreibung von Jellyfin: https://api.jellyfin.org
/// </summary>
public interface IPluginServer
{
    string? ServerName { get; }
    string? UserName { get; }
    string? UserId { get; }
    bool IsAdmin { get; }

    /// <summary>GET, Antwort als Text (meistens JSON).</summary>
    Task<string> GetAsync(string path, CancellationToken ct = default);

    /// <summary>POST mit JSON-Inhalt (oder ohne), Antwort als Text.</summary>
    Task<string> PostAsync(string path, string? json = null, CancellationToken ct = default);

    /// <summary>DELETE.</summary>
    Task DeleteAsync(string path, CancellationToken ct = default);

    /// <summary>Ein Titel mit den wichtigsten Angaben, oder null, wenn es ihn nicht gibt.</summary>
    Task<MediaItem?> GetItemAsync(string itemId, CancellationToken ct = default);

    /// <summary>Suche wie in der Flimmer-Suche (Filme, Serien, Folgen, Musik, Bücher ...).</summary>
    Task<IReadOnlyList<MediaItem>> SearchAsync(string text, CancellationToken ct = default);
}
