# Flimmer Companion – Jellyfin-Plugin

Server-Erweiterung für den Windows-Client **Flimmer**. Flimmer funktioniert auch ohne das Plugin;
mit dem Plugin kommen diese Funktionen dazu:

- **Einstellungen synchronisieren** – Puffer-/Vorlade-Zeit, Sprachen, Untertitel-Stil usw. werden pro Benutzer
  auf dem Server gespeichert und sind auf jedem PC gleich.
- **Offizielle Trailer** – nur Trailer und Teaser, die bei TMDb als *offiziell* markiert sind (YouTube). Wahlweise nur gestreamt oder je Film/Serie auf den Server geladen (yt-dlp + deno, vom Plugin selbst heruntergeladen); Trailer verschwinden mit ihrem Titel aus der Bibliothek.
  Bevorzugt in der Metadaten-Sprache des Servers, sonst Englisch.
- **Kalender** – kommende (und gerade gelaufene) Folgen der Serien in deinen Bibliotheken, mit Hinweis,
  ob die Folge schon da ist.
- **Bilder für Discord Rich Presence** – öffentliche Poster-Adresse (TMDb) zum gerade laufenden Film oder zur Serie,
  weil Discord den eigenen Jellyfin-Server nicht erreichen kann.
- **Statistiken** – geschaute Stunden, Filme, Folgen, Genres, Monate, meistgeschaute Serien.
- **Offline geschaut** – was der Client offline geschaut hat, wird beim nächsten Online-Gehen gemeldet und
  im Aktivitätsprotokoll des Dashboards angezeigt („*Name* hat offline *Titel* geschaut“).
  Den Fortschritt (gesehen / Position) setzt der Client selbst über die normale Jellyfin-API.
- **Chat beim gemeinsamen Schauen** (ab 1.1) – kleiner Chat für SyncPlay-Gruppen. Nachrichten liegen nur im
  Arbeitsspeicher (höchstens 200 pro Gruppe, 12 Stunden). Andere Geräte der Gruppe (z. B. die Jellyfin-Weboberfläche)
  bekommen die Nachricht zusätzlich als kurze Einblendung.

Gebaut für **Jellyfin 12.4.0** (.NET 10).

> Das zweite Plugin in diesem Ordner, **Flimmer Werkzeuge** (`Jellyfin.Plugin.FlimmerTools`), hat eine eigene
> Anleitung: [werkzeuge/README.md](werkzeuge/README.md).

## Installieren über das Plugin-Repository (empfohlen)

1. Jellyfin-Dashboard → **Plugins** → **Repositories** (bzw. *Kataloge*) → **+**
2. Name: `Flimmer`, Adresse:
   ```
   https://raw.githubusercontent.com/ErikEdits/Flimmer/main/server-plugin/manifest.json
   ```
3. Im **Katalog** „Flimmer Companion“ auswählen → **Installieren**.
4. Jellyfin neu starten (Tray-Symbol → Restart, oder Dashboard → Neustart).

Updates erscheinen danach automatisch im Katalog.

## Manuell installieren

1. `flimmer-companion_1.3.0.0.zip` vom [Release plugin-v1.3.0.0](https://github.com/ErikEdits/Flimmer/releases/tag/plugin-v1.3.0.0) herunterladen und entpacken (oder selbst bauen, siehe unten).
2. Den Inhalt (`Jellyfin.Plugin.Flimmer.dll` + `meta.json`) in einen neuen Ordner kopieren:
   ```
   C:\ProgramData\Jellyfin\Server\plugins\Flimmer Companion_1.3.0.0\
   ```
   (dafür braucht man Administratorrechte)
3. Jellyfin neu starten.

## Einstellungen

Dashboard → Plugins → **Flimmer Companion**:

| Einstellung | Bedeutung |
|---|---|
| Eigener TMDb-API-Schlüssel | optional. Leer = Jellyfins eingebauter TMDb-Zugang wird benutzt. |
| Eigene Discord-Anwendungs-ID | optional. Leer = die Flimmer-Anwendung (`1585780276112654368`) wird an die Clients für Rich Presence weitergegeben. |
| Jellyseerr-Adresse | optional. Wird an die Clients weitergegeben. |
| Kalender: Tage im Voraus | Standard 30, höchstens 90. |
| Trailer abspielen | **Nur streamen** (Standard): Trailer kommen beim Abspielen von YouTube, auf dem Server wird nichts gespeichert. **Auf den Server laden**: je Film und Serie ein offizieller Trailer wird mit yt-dlp auf den Server geladen (siehe unten). |
| Qualität, Höchstzahl pro Lauf, Ordner, Pfad zu yt-dlp | nur bei „Auf den Server laden“. |
| Trailer / Kalender / Statistiken / Chat | einzeln abschaltbar. |

## API

Alle Endpunkte brauchen einen angemeldeten Jellyfin-Benutzer (normaler `Authorization: MediaBrowser … Token="…"`-Header).
Antworten sind JSON in camelCase. IDs werden wie bei Jellyfin ohne Bindestriche geliefert; beide Schreibweisen werden angenommen.

| Methode | Pfad | Beschreibung |
|---|---|---|
| GET | `/Flimmer/Info` | `{ version, features[], discordClientId, jellyseerrUrl }` |
| GET | `/Flimmer/UserSettings` | gespeicherte Client-Einstellungen des Benutzers (`{}` wenn keine) |
| POST | `/Flimmer/UserSettings` | beliebiges JSON-Objekt speichern (max. 64 KB, sonst 413) → 204 |
| GET | `/Flimmer/Trailers/{itemId}` | `[{ name, site, key, url, type, official, language }]` – Film, Serie, Staffel oder Folge. Liegt der Trailer auf dem Server, kommt zuerst ein Eintrag mit `site: "Server"` und einem signierten `url`-Pfad (6 Stunden gültig, ohne Anmeldung abspielbar). |
| GET | `/Flimmer/Trailers/{itemId}/File` | gespeicherter Trailer als MP4 (mit Anmeldung, Range-Anfragen) |
| GET | `/Flimmer/Trailers/Status` | nur Admins: Modus, yt-dlp- und deno-Version, Anzahl, Größe, Ordner, letzte Fehler |
| POST | `/Flimmer/Trailers/YtDlp` | nur Admins: yt-dlp und deno im Hintergrund herunterladen (202) |
| POST | `/Flimmer/Trailers/{itemId}/Download` | nur Admins: Trailer dieses Titels sofort laden |
| GET | `/Flimmer/Calendar?start=YYYY-MM-DD&end=YYYY-MM-DD` | `[{ seriesId, seriesName, seasonNumber, episodeNumber, episodeName, airDate, overview, inLibrary, episodeId, posterUrl }]` – Standard: heute −7 bis heute +30, max. 90 Tage |
| GET | `/Flimmer/PublicImage/{itemId}` | `{ title, subtitle, posterUrl, type }` – z. B. `subtitle = "S1:E3 · Folgentitel"` |
| GET | `/Flimmer/Stats` | `{ totalHours, moviesWatched, episodesWatched, byGenre[], byMonth[], topSeries[], offlineHours, offlineSessions }` |
| GET | `/Flimmer/Chat/{groupId}?since={id}` | Nachrichten der SyncPlay-Gruppe mit `id > since` (Standard 0), älteste zuerst: `[{ id, groupId, userId, userName, text, utc }]` |
| POST | `/Flimmer/Chat/{groupId}` | `{ text }` (wird getrimmt, max. 500 Zeichen) → die gespeicherte Nachricht; leer → 400. Nur für Mitglieder der Gruppe (sonst 403, unbekannte Gruppe 404) |
| POST | `/Flimmer/OfflinePlayback` | `[{ itemId, startedUtc, endedUtc, watchedTicks, positionTicks, played }]` → `{ accepted }` (doppelte Sitzungen werden ignoriert) |

Ist eine Funktion in den Einstellungen abgeschaltet, fehlt sie in `features` und der Endpunkt antwortet mit 404.

Gespeichert wird im Jellyfin-Datenordner unter `data\flimmer\` (`users\<id>.json`, `offline\<id>.jsonl`).

## Bauen

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Braucht das .NET-10-SDK. Die Jellyfin-DLLs werden direkt aus `C:\Program Files\Jellyfin\Server` referenziert
(anderer Pfad: `-JellyfinDir ...`). Das Skript

- baut die DLL (Release),
- packt `dist\flimmer-companion_<version>.zip` (DLL + `meta.json`),
- berechnet die MD5-Prüfsumme und trägt Version, Prüfsumme und Download-Adresse in `manifest.json` ein.

Für das Plugin „Flimmer Werkzeuge“: `build.ps1 -Plugin werkzeuge` (Tag `werkzeuge-v<version>`, ZIP `flimmer-werkzeuge_<version>.zip`).
Das Skript lässt die anderen Pakete in `manifest.json` unverändert.

Neue Version: `build.ps1 -Version 1.0.1.0 -Changelog "Was neu ist"`. Danach auf GitHub ein Release mit dem Tag
`plugin-v1.0.1.0` anlegen, die ZIP-Datei anhängen und `manifest.json` committen und pushen.
Wichtig: Die ZIP-Datei im Release muss genau die sein, die das Skript gebaut hat – sonst stimmt die Prüfsumme nicht.

## Testen

Siehe `..\test\README.md` – ein getrennter Test-Jellyfin auf Port 8198 mit Testvideos; der echte Server wird nicht angefasst.
