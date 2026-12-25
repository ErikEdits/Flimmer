namespace Flimmer.Core;

/// <summary>Texts for photos, books, live TV, podcasts and watching together.</summary>
public static partial class Loc
{
    private static readonly Dictionary<string, string> De2 = new()
    {
        ["Common.Close"] = "Schließen",
        // photos
        ["Photo.Slideshow"] = "Diashow", ["Photo.Folders"] = "Ordner", ["Photo.Timeline"] = "Zeitleiste",
        ["Photo.SortDate"] = "Sortierung: Datum", ["Photo.SortName"] = "Sortierung: Name",
        ["Photo.Count"] = "{0} Elemente", ["Photo.NoDate"] = "Ohne Datum", ["Photo.OnlineOnly"] = "Fotos gibt es nur mit Verbindung zum Server.",
        ["Photo.ZoomIn"] = "Vergrößern (+)", ["Photo.ZoomOut"] = "Verkleinern (−)", ["Photo.Rotate"] = "Drehen (R)", ["Photo.Info"] = "Infos (I)",
        ["Photo.Save"] = "Original speichern", ["Photo.Saved"] = "Foto gespeichert", ["Photo.Image"] = "Bild",
        ["Photo.Name"] = "Name", ["Photo.Taken"] = "Aufgenommen", ["Photo.Size"] = "Größe", ["Photo.Camera"] = "Kamera",
        ["Photo.Exposure"] = "Belichtung", ["Photo.Place"] = "Ort (GPS)", ["Photo.File"] = "Datei",
        // books
        ["Book.Read"] = "Lesen", ["Book.Continue"] = "Weiterlesen", ["Book.FromStart"] = "Von vorn", ["Book.Finished"] = "Gelesen",
        ["Book.MarkRead"] = "Als gelesen markieren", ["Book.MarkUnread"] = "Als ungelesen markieren",
        ["Book.AtPage"] = "Zuletzt auf Seite {0}", ["Book.AtChapter"] = "Zuletzt in Kapitel {0}", ["Book.Chapter"] = "Kapitel {0}",
        ["Book.Comic"] = "Comic", ["Book.Book"] = "Buch", ["Book.Contents"] = "Inhalt", ["Book.Smaller"] = "Schrift kleiner", ["Book.Bigger"] = "Schrift größer",
        ["Book.Theme"] = "Farben: dunkel / sepia / hell", ["Book.FitWidth"] = "Seitenbreite / ganze Seite", ["Book.TwoPages"] = "Doppelseiten an/aus",
        ["Book.RightToLeft"] = "Leserichtung rechts nach links (Manga)", ["Book.Empty"] = "Das Buch enthält keine lesbaren Seiten.",
        ["Book.NeedDownload"] = "Offline kann nur ein heruntergeladenes Buch gelesen werden.",
        ["Book.Unsupported"] = "Das Format {0} kann Flimmer noch nicht anzeigen (unterstützt: EPUB, PDF, CBZ, CBR, CB7).",
        // live TV
        ["Tv.Title"] = "Live-TV", ["Tv.Channels"] = "Sender", ["Tv.Guide"] = "TV-Programm", ["Tv.Recordings"] = "Aufnahmen", ["Tv.Scheduled"] = "Geplant",
        ["Tv.OnlineOnly"] = "Live-TV gibt es nur mit Verbindung zum Server.", ["Tv.NoChannels"] = "Der Server hat keine Sender.",
        ["Tv.NoInfo"] = "Keine Programminfos", ["Tv.Next"] = "Danach:", ["Tv.Watch"] = "Ansehen", ["Tv.Record"] = "Aufnehmen",
        ["Tv.RecordSeries"] = "Serie aufnehmen", ["Tv.CancelRecord"] = "Aufnahme abbrechen", ["Tv.CancelSeries"] = "Serienaufnahme beenden",
        ["Tv.Scheduled1"] = "Aufnahme geplant", ["Tv.Cancelled"] = "Aufnahme abgebrochen", ["Tv.WillRecord"] = "Wird aufgenommen",
        ["Tv.NoRecordings"] = "Noch keine Aufnahmen.", ["Tv.Upcoming"] = "Geplante Aufnahmen", ["Tv.NoTimers"] = "Keine Aufnahmen geplant.",
        // watching together
        ["Nav.Sync"] = "Gemeinsam schauen", ["Sync.Title"] = "Gemeinsam schauen",
        ["Sync.Hint"] = "Mit anderen auf demselben Jellyfin-Server synchron schauen (SyncPlay): Pause, Weiter und Springen gelten für alle.",
        ["Sync.Offline"] = "Gemeinsam schauen geht nur mit Verbindung zum Server.", ["Sync.Create"] = "Gruppe erstellen", ["Sync.DefaultName"] = "Gruppe von {0}",
        ["Sync.Groups"] = "Offene Gruppen", ["Sync.NoGroups"] = "Gerade keine offenen Gruppen.", ["Sync.Join"] = "Beitreten", ["Sync.Leave"] = "Gruppe verlassen",
        ["Sync.Members"] = "Dabei: {0}", ["Sync.HowTo"] = "Starte einfach einen Film oder eine Folge – er läuft dann bei allen in der Gruppe. Im Player öffnet C den Chat.",
        ["Sync.NoChat"] = "Chat braucht das Flimmer-Companion-Plugin ab 1.1 auf dem Server.", ["Sync.Chat"] = "Chat", ["Sync.Send"] = "Senden", ["Sync.Refresh"] = "Aktualisieren", ["Nav.Menu"] = "Menü", ["Nav.TvMode"] = "TV-Modus (F11)", ["Home.MyMedia"] = "Meine Medien", ["Cast.ThisPc"] = "Dieser PC", ["Cast.Searching"] = "Suche Geräte im Heimnetz …", ["Cast.NoneFound"] = "Keine Geräte gefunden (Fernseher an? gleiches WLAN?)", ["Cast.SearchAgain"] = "Erneut suchen", ["Cast.AlwaysConvert"] = "Immer umwandeln lassen", ["Cast.AlwaysConvertHint"] = "Für Fernseher, die die Originaldatei nicht abspielen: der Server wandelt in H.264/AAC um.", ["Cast.On"] = "Läuft auf {0}", ["Cast.Loading"] = "wird gestartet …", ["Cast.Buffering"] = "lädt …", ["Cast.Paused"] = "pausiert", ["Cast.Stop"] = "Beenden", ["Cast.Title"] = "Auf Gerät abspielen", ["Trailer.OnServer"] = "vom Server",
        ["Sync.UserJoined"] = "{0} ist beigetreten", ["Sync.UserLeft"] = "{0} hat die Gruppe verlassen", ["Sync.NoAccess"] = "Jemand in der Gruppe hat keinen Zugriff auf diesen Titel.",
        // podcasts
        ["Nav.Podcasts"] = "Podcasts", ["Pod.Title"] = "Podcasts", ["Pod.Refresh"] = "Neue Folgen suchen", ["Pod.SearchOrAdd"] = "Suchen / hinzufügen",
        ["Pod.SearchHint"] = "Name eines Podcasts suchen (Apple-Podcast-Verzeichnis) oder die RSS-Adresse direkt einfügen.",
        ["Pod.Subscriptions"] = "Abonniert", ["Pod.None"] = "Noch keine Podcasts abonniert.", ["Pod.Latest"] = "Neueste Folgen",
        ["Pod.Results"] = "Suchergebnisse", ["Pod.NoHits"] = "Nichts gefunden.", ["Pod.Added"] = "„{0}“ abonniert.", ["Pod.Error"] = "Fehler: {0}",
        ["Pod.BadUrl"] = "Das ist keine gültige Feed-Adresse (http/https).", ["Pod.PlayLatest"] = "Neueste abspielen", ["Pod.Subscribe"] = "Abonnieren",
        ["Pod.Unsubscribe"] = "Abo beenden", ["Pod.AutoDownload"] = "Neue Folgen automatisch laden", ["Pod.Episodes"] = "Folgen ({0})",
        ["Pod.Left"] = "noch {0}", ["Pod.DeleteDownload"] = "Download löschen", ["Pod.CancelDownload"] = "Download abbrechen",
        ["Pod.MarkPlayed"] = "Als gehört markieren", ["Pod.MarkUnplayed"] = "Als ungehört markieren", ["Pod.NewMany"] = "{0} neue Folgen",
        ["Tv.SeriesTimers"] = "Serienaufnahmen", ["Tv.NoSeriesTimers"] = "Keine Serienaufnahmen.", ["Tv.AnyChannel"] = "Auf jedem Sender",
    };

    private static readonly Dictionary<string, string> En2 = new()
    {
        ["Common.Close"] = "Close",
        ["Photo.Slideshow"] = "Slideshow", ["Photo.Folders"] = "Folders", ["Photo.Timeline"] = "Timeline",
        ["Photo.SortDate"] = "Sort: date", ["Photo.SortName"] = "Sort: name",
        ["Photo.Count"] = "{0} items", ["Photo.NoDate"] = "No date", ["Photo.OnlineOnly"] = "Photos need a connection to the server.",
        ["Photo.ZoomIn"] = "Zoom in (+)", ["Photo.ZoomOut"] = "Zoom out (−)", ["Photo.Rotate"] = "Rotate (R)", ["Photo.Info"] = "Info (I)",
        ["Photo.Save"] = "Save original", ["Photo.Saved"] = "Photo saved", ["Photo.Image"] = "Image",
        ["Photo.Name"] = "Name", ["Photo.Taken"] = "Taken", ["Photo.Size"] = "Size", ["Photo.Camera"] = "Camera",
        ["Photo.Exposure"] = "Exposure", ["Photo.Place"] = "Place (GPS)", ["Photo.File"] = "File",
        ["Book.Read"] = "Read", ["Book.Continue"] = "Continue reading", ["Book.FromStart"] = "From the start", ["Book.Finished"] = "Read",
        ["Book.MarkRead"] = "Mark as read", ["Book.MarkUnread"] = "Mark as unread",
        ["Book.AtPage"] = "Last on page {0}", ["Book.AtChapter"] = "Last in chapter {0}", ["Book.Chapter"] = "Chapter {0}",
        ["Book.Comic"] = "Comic", ["Book.Book"] = "Book", ["Book.Contents"] = "Contents", ["Book.Smaller"] = "Smaller text", ["Book.Bigger"] = "Bigger text",
        ["Book.Theme"] = "Colours: dark / sepia / light", ["Book.FitWidth"] = "Fit width / whole page", ["Book.TwoPages"] = "Two pages on/off",
        ["Book.RightToLeft"] = "Right-to-left reading (manga)", ["Book.Empty"] = "The book has no readable pages.",
        ["Book.NeedDownload"] = "Offline, only downloaded books can be read.",
        ["Book.Unsupported"] = "Flimmer cannot show {0} yet (supported: EPUB, PDF, CBZ, CBR, CB7).",
        ["Tv.Title"] = "Live TV", ["Tv.Channels"] = "Channels", ["Tv.Guide"] = "TV guide", ["Tv.Recordings"] = "Recordings", ["Tv.Scheduled"] = "Scheduled",
        ["Tv.OnlineOnly"] = "Live TV needs a connection to the server.", ["Tv.NoChannels"] = "The server has no channels.",
        ["Tv.NoInfo"] = "No programme info", ["Tv.Next"] = "Next:", ["Tv.Watch"] = "Watch", ["Tv.Record"] = "Record",
        ["Tv.RecordSeries"] = "Record series", ["Tv.CancelRecord"] = "Cancel recording", ["Tv.CancelSeries"] = "Stop series recording",
        ["Tv.Scheduled1"] = "Recording scheduled", ["Tv.Cancelled"] = "Recording cancelled", ["Tv.WillRecord"] = "Will be recorded",
        ["Tv.NoRecordings"] = "No recordings yet.", ["Tv.Upcoming"] = "Scheduled recordings", ["Tv.NoTimers"] = "No recordings scheduled.",
        ["Nav.Sync"] = "Watch together", ["Sync.Title"] = "Watch together",
        ["Sync.Hint"] = "Watch in sync with others on the same Jellyfin server (SyncPlay): pause, play and seeking apply to everyone.",
        ["Sync.Offline"] = "Watching together needs a connection to the server.", ["Sync.Create"] = "Create group", ["Sync.DefaultName"] = "{0}'s group",
        ["Sync.Groups"] = "Open groups", ["Sync.NoGroups"] = "No open groups right now.", ["Sync.Join"] = "Join", ["Sync.Leave"] = "Leave group",
        ["Sync.Members"] = "In the group: {0}", ["Sync.HowTo"] = "Just start a movie or an episode – it plays for everyone in the group. In the player, C opens the chat.",
        ["Sync.NoChat"] = "The chat needs the Flimmer Companion plugin 1.1 or newer on the server.", ["Sync.Chat"] = "Chat", ["Sync.Send"] = "Send", ["Sync.Refresh"] = "Refresh", ["Nav.Menu"] = "Menu", ["Nav.TvMode"] = "TV mode (F11)", ["Home.MyMedia"] = "My media", ["Cast.ThisPc"] = "This PC", ["Cast.Searching"] = "Looking for devices on the home network …", ["Cast.NoneFound"] = "No devices found (TV on? same Wi-Fi?)", ["Cast.SearchAgain"] = "Search again", ["Cast.AlwaysConvert"] = "Always convert", ["Cast.AlwaysConvertHint"] = "For TVs that cannot play the original file: the server converts to H.264/AAC.", ["Cast.On"] = "Playing on {0}", ["Cast.Loading"] = "starting …", ["Cast.Buffering"] = "loading …", ["Cast.Paused"] = "paused", ["Cast.Stop"] = "Stop", ["Set.StartDelay"] = "Pre-buffer before start", ["Set.StartDelayHint"] = "This many seconds of video are loaded before playback starts – also after a stall (0 = at once). Not for downloads.", ["Cast.Title"] = "Play on a device", ["Trailer.OnServer"] = "from server",
        ["Sync.UserJoined"] = "{0} joined", ["Sync.UserLeft"] = "{0} left the group", ["Sync.NoAccess"] = "Someone in the group cannot access this title.",
        ["Nav.Podcasts"] = "Podcasts", ["Pod.Title"] = "Podcasts", ["Pod.Refresh"] = "Check for new episodes", ["Pod.SearchOrAdd"] = "Search / add",
        ["Pod.SearchHint"] = "Search a podcast by name (Apple podcast directory) or paste its RSS address.",
        ["Pod.Subscriptions"] = "Subscribed", ["Pod.None"] = "No podcasts subscribed yet.", ["Pod.Latest"] = "Latest episodes",
        ["Pod.Results"] = "Search results", ["Pod.NoHits"] = "Nothing found.", ["Pod.Added"] = "Subscribed to “{0}”.", ["Pod.Error"] = "Error: {0}",
        ["Pod.BadUrl"] = "That is not a valid feed address (http/https).", ["Pod.PlayLatest"] = "Play latest", ["Pod.Subscribe"] = "Subscribe",
        ["Pod.Unsubscribe"] = "Unsubscribe", ["Pod.AutoDownload"] = "Download new episodes automatically", ["Pod.Episodes"] = "Episodes ({0})",
        ["Pod.Left"] = "{0} left", ["Pod.DeleteDownload"] = "Delete download", ["Pod.CancelDownload"] = "Cancel download",
        ["Pod.MarkPlayed"] = "Mark as played", ["Pod.MarkUnplayed"] = "Mark as unplayed", ["Pod.NewMany"] = "{0} new episodes",
        ["Tv.SeriesTimers"] = "Series recordings", ["Tv.NoSeriesTimers"] = "No series recordings.", ["Tv.AnyChannel"] = "On any channel",
    };
}
