# Flimmer – eigener Jellyfin-Client für Windows ...

Flimmer ist ein Windows-Programm (WPF, .NET 10) für einen bestehenden Jellyfin-Server, mit Offline-Downloads.
Es gibt keinen eigenen Server: Du meldest dich mit deinem Jellyfin-Konto an, per Benutzername/Passwort oder Quick Connect.
Zusätzlich gibt es das Server-Plugin **Flimmer Companion**. Es liefert Trailer aus offiziellen Quellen,
den Kalender (TMDb), Statistiken, Discord-Bilder und den Abgleich von Einstellungen und Offline-Wiedergaben.
Das zweite Plugin **Flimmer Werkzeuge** startet eigene Programme und Skripte (z. B. einen Downloader) direkt im
Jellyfin-Dashboard, mit Konsole im Browser und Zielordner, siehe [server-plugin/werkzeuge](server-plugin/werkzeuge/README.md).

Anleitungen, Einstellungen, Tasten und Hilfe bei Problemen stehen im **[Wiki](https://github.com/ErikEdits/Flimmer/wiki)**.

Flimmer ist kostenlos. Wenn du die Entwicklung unterstützen möchtest, freue ich mich über eine Spende: **[paypal.me/ErikMuks](https://paypal.me/ErikMuks)**

## Installation – Schritt für Schritt

### Schritt 1: Plugin auf dem Jellyfin-Server installieren

Das Plugin ist freiwillig. Flimmer läuft auch ohne, dann fehlen aber Trailer, Kalender, Statistik,
Discord-Bilder und der Abgleich der Einstellungen. Du brauchst dafür ein **Admin-Konto** auf deinem Jellyfin-Server.

1. Jellyfin im Browser öffnen und als Admin anmelden.
2. **Dashboard** öffnen (Menü oben links → *Dashboard*).
3. Links auf **Plugins** gehen, dann auf **Repositorys** (in manchen Versionen: Zahnrad im Reiter *Katalog*).
4. Auf **+** (Hinzufügen) klicken und eintragen:
   - **Name:** `Flimmer`
   - **Adresse (URL):**
     ```
     https://raw.githubusercontent.com/ErikEdits/Flimmer/main/server-plugin/manifest.json
     ```
5. Speichern. Danach im **Katalog** nach **Flimmer Companion** suchen, anklicken und **Installieren**.
6. **Jellyfin neu starten**: Dashboard → *Neustart*, oder über das Jellyfin-Symbol im Tray → *Restart*.
7. Prüfen: Unter *Plugins → Meine Plugins* steht jetzt „Flimmer Companion 1.0.0.0“ als *Aktiv*.

Neue Plugin-Versionen erscheinen danach automatisch im Katalog.

**Ohne Repository (manuell):** Die ZIP-Datei vom
[Release plugin-v1.3.0.0](https://github.com/ErikEdits/Flimmer/releases/tag/plugin-v1.3.0.0) herunterladen und entpacken.
Den Inhalt nach `C:\ProgramData\Jellyfin\Server\plugins\Flimmer Companion_1.3.0.0\` kopieren (braucht Admin-Rechte),
dann Jellyfin neu starten.

### Schritt 2: Plugin einstellen (optional)

Dashboard → Plugins → **Flimmer Companion** anklicken:

| Einstellung | Wofür |
|---|---|
| Eigener TMDb-API-Schlüssel | Leer lassen = Jellyfins eingebauter TMDb-Zugang wird benutzt (reicht normalerweise). |
| Eigene Discord-Anwendungs-ID | Leer lassen = die Flimmer-Anwendung wird benutzt, Discord zeigt „Schaut Flimmer“ mit Titelbild. Nur für einen eigenen Namen nötig (siehe unten). |
| Jellyseerr-Adresse | Nur wenn du Jellyseerr nutzt: dessen Adresse, meist Port **5055** (z. B. `http://192.168.1.10:5055`), **nicht** die Jellyfin-Adresse. Sonst leer lassen. |
| Chat beim gemeinsamen Schauen | ab Plugin 1.1, einzeln abschaltbar. |
| Kalender: Tage im Voraus | Standard 30, höchstens 90. |
| Trailer abspielen | **Nur streamen** (Standard): Trailer kommen beim Abspielen von YouTube, auf dem Server wird nichts gespeichert. **Auf den Server laden**: je Film und Serie ein offizieller Trailer wird mit yt-dlp auf den Server geladen (siehe unten). |
| Trailer / Kalender / Statistiken | einzeln abschaltbar. |

**Trailer auf den Server laden (freiwillig):**

1. Bei *Trailer abspielen* „Auf den Server laden“ wählen und speichern.
2. Auf **„yt-dlp und deno herunterladen“** drücken. Das Plugin holt beide Programme von den offiziellen GitHub-Seiten (etwa 60 MB). YouTube lässt den Download nur mit beiden zu. Darunter steht, ob alles gefunden wurde.
3. Neue Filme und Serien bekommen ihren Trailer kurz nach dem Scan. Für die schon vorhandenen läuft jede Nacht um 4 Uhr die Aufgabe *Dashboard → Geplante Aufgaben → „Flimmer: Trailer auf den Server laden“* (höchstens 30 pro Lauf, einstellbar). Du kannst sie dort auch sofort starten.
4. Verschwindet ein Film oder eine Serie aus der Bibliothek, wird der Trailer mit gelöscht. Zurück auf „Nur streamen“ entfernt die Aufgabe alle geladenen Trailer.

Flimmer spielt dann den Trailer vom Server und streamt nur, wenn dort keiner liegt.
Hinweis: Herunterladen von YouTube verstößt gegen die YouTube-Nutzungsbedingungen. Nur für den eigenen, privaten Server, auf eigene Verantwortung.

**Discord-Status („Schaut Flimmer“):**

Ab Plugin 1.3 musst du dafür nichts einrichten. Das Plugin gibt die Flimmer-Anwendung (ID `1585780276112654368`) an die Clients weiter,
die Poster kommen automatisch. In Flimmer unter *Einstellungen → Allgemein* ist „Discord-Status“ an, sobald die Discord-App am PC läuft.

Nur wenn Discord einen eigenen Namen zeigen soll (z. B. „Schaut Jellyfin“), trägst du im Plugin eine eigene Anwendungs-ID ein:

1. <https://discord.com/developers/applications> öffnen und mit deinem Discord-Konto anmelden.
2. **New Application** anlegen und den Namen eingeben, den Discord als „Schaut …“ zeigen soll.
3. Die **Application ID** kopieren und im Plugin eintragen. Bilder musst du nicht hochladen, die Poster kommen automatisch.

Wichtig: Es ist die **Application ID** (eine reine Zahl), kein Bot-Token und kein Client Secret, die braucht Flimmer nie. Nach dem Ändern Flimmer neu starten.
Die **Discord-Desktop-App** muss auf demselben PC laufen (Discord im Browser geht nicht).
In Discord muss *Einstellungen → Aktivitätsdatenschutz → „Aktuelle Aktivität als Statusmeldung anzeigen“* an sein.

**Discord-Status beim Schauen im Browser (ab Flimmer 0.3.2):** Schaust du Jellyfin im Browser, am Fernseher oder am Handy,
zeigt Discord das auch – solange Flimmer auf deinem PC läuft. Flimmer startet dafür mit Windows unsichtbar im Tray
(unten rechts) und fragt den Server alle paar Sekunden, was dein Konto gerade abspielt.
Der Browser selbst kann nicht mit Discord sprechen, deshalb braucht es Flimmer dafür.
Abschalten geht unter *Einstellungen → Allgemein* („Mit Windows im Hintergrund starten“ und „Discord-Status auch beim Schauen im Browser …“).

### Schritt 3: Flimmer auf dem PC installieren

1. Unter [Releases](https://github.com/ErikEdits/Flimmer/releases/latest) die Datei **`Flimmer-Setup-….exe`** herunterladen.
2. Doppelklicken und durchklicken. Es braucht **keine Admin-Rechte** und kein extra .NET, der Player ist schon drin.
   Windows SmartScreen kann beim ersten Mal „Unbekannter Herausgeber“ zeigen: *Weitere Informationen → Trotzdem ausführen*.
3. Flimmer starten (Startmenü oder Desktop-Symbol):
   - Flimmer sucht deinen Server im Heimnetz. Sonst gibst du die Adresse ein, z. B. `192.168.178.20:8096`.
   - Dann mit deinem Jellyfin-Konto anmelden: Benutzername und Passwort, oder **Quick Connect**. Dafür in einer anderen angemeldeten Jellyfin-App den angezeigten Code eingeben.

Neue Versionen meldet Flimmer selbst (*Einstellungen → Info → Updates → Jetzt prüfen*) und installiert sie mit einem Klick.
Deinstallieren: Windows-Einstellungen → Apps → Flimmer.

**Selbst bauen** (nur für Entwickler): .NET 10 SDK installieren, Repository klonen, die `libmpv-2.dll` von
<https://github.com/shinchiro/mpv-winbuild-cmake/releases> (`mpv-dev-x86_64-….7z`) nach `client\third_party\mpv\` legen,
dann `dotnet build -c Release` in `client\Flimmer`. Den Installer baut `installer\build.ps1` (braucht Inno Setup 6).

Unter *Einstellungen → Info* siehst du, ob das Plugin erkannt wurde („Flimmer Companion 1.0.0.0 ✓“).

### Zusatz: Plugin „Flimmer Werkzeuge“ (freiwillig, nur für Admins)

Im selben Katalog gibt es **Flimmer Werkzeuge**. Damit legst du Programme und Skripte (`.sh`, `.py`, `.ps1`,
Programme, …) in einen Ordner auf dem Server und startest sie im Dashboard unter **Werkzeuge**:
mit Zielordner, Eingabe und einer echten Konsole im Browser. Öffnet ein Programm eine eigene Weboberfläche,
zeigt das Plugin sie über Jellyfin an, ohne dass du einen Port freigibst.
Für den Flimmer-Client wird es nicht gebraucht. Anleitung: [server-plugin/werkzeuge/README.md](server-plugin/werkzeuge/README.md)
und im [Wiki](https://github.com/ErikEdits/Flimmer/wiki/Plugin-Flimmer-Werkzeuge).

## Plugins für Flimmer

Flimmer selbst lässt sich ab Version 0.4.0 mit Plugins erweitern (nicht zu verwechseln mit den Jellyfin-Plugins oben,
die auf dem Server laufen). Ein Flimmer-Plugin kann fast alles umbauen: eigene Seiten und Knöpfe, Reihen auf der
Startseite, Einträge im Rechtsklick-Menü, Farben, Texte und Logo, ganze Seiten ersetzen, Teile ausblenden und den
Player steuern.

- **Installieren:** links im Menü **Plugins** → **Plugin-Datei installieren** (oder die Datei auf die Seite ziehen).
- **Aus einer Plugin-Liste:** unter **Plugins → Repositorys** die Adresse einer Liste eintragen, so wie bei Jellyfin.
  Dann stehen die Plugins unter **Katalog** und Flimmer meldet Updates. Es ist keine Liste voreingestellt.
- **Sicherheit:** Plugins laufen mit denselben Rechten wie Flimmer. Vor dem Installieren zeigt Flimmer, was ein Plugin
  darf (Zugriff auf den Server, Player steuern). Pakete aus einer Liste brauchen eine Prüfsumme, sonst installiert
  Flimmer nichts. Stürzt Flimmer beim Start eines Plugins ab, ist genau dieses Plugin beim nächsten Start aus.
  `Flimmer.exe --ohne-plugins` startet ohne Plugins.

Eigene Plugins bauen: Anleitung, Vorlage und sechs Beispiele stehen im
[Flimmer-SDK](https://github.com/ErikEdits/Flimmer-SDK). Die Schnittstelle liegt in `client\Flimmer.Plugins`.

## Ordner

| Ordner | Inhalt |
|---|---|
| `client\Flimmer` | der Windows-Client |
| `client\Flimmer.Plugins` | die Schnittstelle für Plugins (MIT-Lizenz, auch im Flimmer-SDK) |
| `client\third_party\mpv` | `libmpv-2.dll` (Player, shinchiro-Build 20261210, 123 MB – nicht ins Git) |
| `server-plugin` | Jellyfin-Plugins „Flimmer Companion“ und „Flimmer Werkzeuge“ (`Jellyfin.Plugin.FlimmerTools`) + `manifest.json` fürs Repository |
| `test` | eigener Test-Jellyfin (Port 8198) + Testvideos + Selbsttests |

## Lizenz

Flimmer steht ab Version 0.4.0 unter der **Apache-Lizenz 2.0** (siehe `LICENSE` und `NOTICE`).
Versionen bis 0.3.5 sind unter der MIT-Lizenz erschienen und bleiben es.

Du darfst Flimmer frei benutzen, verändern, weitergeben und auch verkaufen, zum Beispiel als eigene
Streaming-Plattform mit Abo. Dafür gilt:

- Die Datei `NOTICE` muss mitgeliefert werden. Darin steht, dass die Software auf Flimmer von ErikEdits basiert.
  Am besten steht das auch sichtbar in der App, zum Beispiel unter *Einstellungen → Info* (`Branding.BasedOn`).
- `LICENSE` muss mitgeliefert werden, und geänderte Dateien müssen als geändert erkennbar sein.
- Der Name „Flimmer“ und das Logo gehören nicht zur Lizenz. Eine veränderte Version braucht einen eigenen Namen.

Wie man Flimmer zur eigenen Plattform umbaut, steht im [Flimmer-SDK](https://github.com/ErikEdits/Flimmer-SDK)
(`docs/06-eigene-plattform.md`). Die Plugin-Schnittstelle `client/Flimmer.Plugins` steht unter der MIT-Lizenz,
damit Plugins jede Lizenz haben dürfen.

`libmpv-2.dll` wird nicht mitgeliefert, sie hat ihre eigene Lizenz (mpv: GPL/LGPL).
Das Plugin „Flimmer Werkzeuge“ enthält [xterm.js](https://github.com/xtermjs/xterm.js) (MIT).
Zum Bauen lädst du sie von <https://github.com/shinchiro/mpv-winbuild-cmake/releases> (`mpv-dev-x86_64-*.7z`)
und legst sie nach `client\third_party\mpv\libmpv-2.dll`.

## Bauen und starten

```powershell
cd client\Flimmer
dotnet build -c Debug
.\bin\Debug\net10.0-windows10.0.19041.0\Flimmer.exe
```

Daten liegen in `%APPDATA%\Flimmer`, Downloads standardmäßig in `Videos\Flimmer`.
Mit der Umgebungsvariable `FLIMMER_HOME` nutzt Flimmer einen anderen Datenordner (zum Testen).

## Testen (nur gegen den Test-Server, nie gegen den echten)

```powershell
python -I test\client_selftest.py
```

Dieser Test läuft in drei Phasen:

1. **online**: Anmeldung, falsches Passwort, Bibliotheken, Suche, Streamen mit mpv, Fortschrittsmeldung und drei Downloads (2× Original, 1× 720p mit externen Untertiteln).
   Dazu Musik (stumm): Alben, Interpreten, Songtexte, Radio, Wiedergabe mit lückenlosem Übergang, Warteschlange bearbeiten, Zufall, Wiederholen, Equalizer, Album-Download mit Cover und Songtext.
2. **offline**: Der Test-Server wird gestoppt. Geprüft werden die lokale Wiedergabe, gespeicherter Fortschritt, „gesehen“ und Favorit, dazu heruntergeladene Musik mit Songtext.
   Außerdem Fotos (Ordner, Zeitstrahl, Originale), Bücher (EPUB, PDF, Comics, Lesestand, Download), Live-TV (Sender, Programm, Aufnahme planen und löschen, Livestream), Podcasts (Feed, Abo, Position merken, Download, neue Folgen), Gemeinsam schauen (SyncPlay mit Ersatz-Player, Pause/Springen/Weiter, Chat mit zweiter Person) und Cast mit einem Ersatz-Fernseher und einem Ersatz-Chromecast aus `test\fake_cast.py` (finden, abspielen über das Relais, Pause, Springen, Lautstärke, nächste Folge, Umwandlung als HLS).
3. **sync**: Der Server startet wieder. Prüft, ob Fortschritt, „gesehen“, Favorit und Offline-Sitzungen beim Server ankommen und ob der Konflikt-Fall richtig entschieden wird.

Er benutzt das Wegwerf-Profil `test\client-home`.

Plugins prüft ein eigener Test, ganz ohne Server:

```powershell
python -I test\plugin_test.py          # baut die Beispiele aus ..\flimmer-sdk, installiert, startet, schaltet ab, Updates, Katalog, Absturz, Start ohne Plugins
python -I test\plugin_test.py --ui     # dazu Bilder der Plugin-Seiten (braucht das Profil aus client_selftest.py und den Test-Server)
```

Die Oberfläche mit Test-Profil direkt auf einer Seite öffnen (nur wenn `FLIMMER_HOME` gesetzt ist):
`FLIMMER_DEBUG_PAGE` = `search`, `downloads`, `settings`, `calendar`, `stats`, `admin`, `music`, `details:Name`, `play:Name`, `mini:Name`, `playmusic:Album`, `nowplaying:Album|queue/lyrics/eq`, `photos[:timeline]`, `photo:Name`, `book:Name`, `read:Name`, `livetv[:guide/recordings/timers]`, `tvprogram`, `podcasts`, `podcast:Feed-Adresse` oder `sync`.

Ohne sichtbares Fenster prüfen: `FLIMMER_OFFSCREEN=1` legt das Fenster außerhalb des Bildschirms ab, `FLIMMER_SCRIPT=test\ui\smoke.txt` führt Schritte aus (`page:`, `key:`, `wait:`, `snap:`, `snapweb:`, `exit`) und speichert Bilder unter `test\ui\out`.

Testmusik (erfundene Namen, reine Testtöne) erzeugt `python -I test\make_media.py --music`; Fotos, Bücher, Live-TV-Sender und einen Test-Podcast erzeugt `--extra`. Eine neue Bibliothek auf einem bestehenden Test-Server legt `python -I test\jf_test.py libraries` an.
Live-TV und Podcast kommen von einem kleinen lokalen Server: `python -I test\jf_test.py streams-start` (Port 8199), danach einmal `python -I test\jf_test.py livetv`.

## Was der Client kann (Stand 0.4.0)

- **Anmelden:**
  - Server im Heimnetz finden (UDP), Anmeldung per Passwort oder Quick Connect
  - mehrere Server und Profile, PIN pro Profil
  - automatischer Wechsel zwischen LAN- und Internet-Adresse
- **Aufbau wie bei Jellyfin:**
  - schmale Leiste oben: Menü, Zurück, Logo, Suche, Abspielen auf Gerät, Downloads, Profil (Einstellungen, Verwaltung, TV-Modus, Benutzer wechseln)
  - das Menü links klappt nur bei Bedarf auf (Menü-Taste, Esc schließt es)
- **Startseite und Bibliothek:**
  - „Meine Medien“: jede Bibliothek als große Kachel
  - Startseite mit Banner, Weiterschauen, Als Nächstes, Favoriten und „Neu in …“; Reihen in den Einstellungen sortierbar
  - Bibliothek mit Sortierung, Filtern, A–Z, Raster/Liste und Postergröße
  - Suche nach Titeln und Personen, Favoriten, Verlauf
- **Detailseite:** Staffeln, Folgen, Kapitel, Besetzung, ähnliche Titel, Versionen, technische Infos, offizielle Trailer (gestreamt oder vom Server, wenn das Plugin sie lädt).
- **Player (libmpv, direkt im Hauptfenster):**
  - Vorpuffern: startet erst, wenn die eingestellten Sekunden Video geladen sind (auch nach einem Stocken); beim Pausieren lädt der Puffer weiter, der helle Streifen in der Zeitleiste zeigt, wie weit geladen ist
  - Puffer-Vorrat (z. B. 120 s) und **Vorladen der nächsten Folge**, sobald die laufende Folge komplett im Puffer ist
  - **mehrere Verbindungen pro Video** (Standard 4): Flimmer lädt die nächsten Stücke gleichzeitig und bekommt so auch dann genug ab, wenn nebenbei andere Programme die Leitung nutzen; abgebrochene oder hängende Verbindungen holen nur den fehlenden Rest neu
  - Intro/Abspann überspringen, nächste Folge mit Countdown, „Schaust du noch?“
  - Untertitel- und Tonspur-Logik (z. B. japanischer Ton → deutsche Untertitel), Trickplay-Vorschau
  - Geschwindigkeit, Qualität, Versatz für Ton und Untertitel, Statistik, Screenshot
  - **F9 = Bildfehler melden:** schreibt Stelle, Messwerte und das dekodierte Bild (`glitch-….png`) in den Log-Ordner; Warnungen von mpv, verworfene und verspätete Bilder stehen ebenfalls im Log
  - TV-Aufnahmen mit Zeilensprung werden automatisch entflechtet; häufen sich Decoderfehler, dekodiert die CPU statt der Grafikkarte
  - Mini-Player in der Ecke, Vollbild, frei belegbare Tasten
- **Downloads:**
  - Warteschlange, Fortsetzen nach Abbruch, Qualitätsstufen, Download „heute Nacht“
  - Speicher-Limit, Bandbreiten-Limit, kein Laden über getaktete Verbindungen
  - nächste Folgen automatisch laden
- **Musik:**
  - Musik-Bibliothek mit Alben, Interpreten, Titeln und Genres; Album- und Interpreten-Seiten
  - Musikleiste unten im Fenster (Mini-Player für Musik), Seite „Läuft gerade“ mit Warteschlange, Songtext und Equalizer
  - lückenlose Wiedergabe, Warteschlange bearbeiten (als Nächstes, anhängen, verschieben, entfernen), Zufall, Wiederholen
  - Radio: ähnliche Titel vom Server, wird beim Hören nachgefüllt
  - Songtexte vom Server, synchron mitlaufend (Klick auf eine Zeile springt dorthin)
  - 10-Band-Equalizer mit Voreinstellungen, gespeichert mit dem Konto
  - Alben und Titel herunterladen (mit Cover und Songtext), offline hören, Wiedergaben werden später gemeldet
  - Windows-Mediensteuerung für Musik und Video: Medientasten, Lautstärke-Anzeige, Sperrbildschirm
- **Fotos:**
  - Ordner und Zeitstrahl nach Aufnahmedatum, Diashow mit Überblendung (Dauer einstellbar)
  - Bildbetrachter mit Zoom, Drehen, Filmstreifen, Aufnahme-Infos (Kamera, Belichtung, Ort) und Original speichern
- **Bücher und Comics:**
  - EPUB mit Inhaltsverzeichnis, Schriftgröße und Hell/Sepia/Dunkel
  - PDF und Comics (CBZ/CBR/CB7) mit Seitenbreite, Doppelseiten und Manga-Leserichtung
  - Lesestand auf dem Server, Bücher herunterladen und offline lesen; der Lesestand wird später übertragen
- **Live-TV:**
  - Senderliste mit laufender Sendung, Programmführer (EPG), Live schauen
  - Aufnahmen und Serienaufnahmen planen und löschen (wenn der Server es dem Konto erlaubt), Aufnahmen ansehen
- **Podcasts:**
  - Suchen (Apple-Podcast-Verzeichnis) oder RSS-Adresse einfügen, Abos werden mit dem Konto gespeichert
  - abspielen im Musik-Player mit gemerkter Position, Folgen herunterladen, auf Wunsch neue Folgen automatisch laden
  - Benachrichtigung bei neuen Folgen
- **Gemeinsam schauen (SyncPlay):**
  - Gruppen erstellen und beitreten; Pause, Weiter und Springen gelten für alle, zeitgleich nach der Server-Uhr
  - Chat in der Gruppe (Taste C im Player, braucht Plugin 1.1)
  - Fernsteuerung aus anderen Jellyfin-Apps („Abspielen auf Flimmer“, Pause, Lautstärke)
- **Abspielen auf einem Gerät (Cast):**
  - findet Fernseher und Lautsprecher mit DLNA sowie Chromecasts im Heimnetz (Knopf oben in der Leiste)
  - Flimmer wird zur Fernbedienung: Pause, Springen, Lautstärke, nächste Folge (läuft auch automatisch weiter); der Fortschritt geht wie gewohnt an den Server
  - das Gerät holt das Video über Flimmer, so klappt es auch, wenn der Server nur über VPN erreichbar ist; heruntergeladene Filme gehen ebenfalls
  - „Immer umwandeln lassen“ für Fernseher, die die Originaldatei nicht abspielen
  - beim ersten Mal fragt Windows, ob Flimmer im Netzwerk erreichbar sein darf: „Private Netzwerke“ erlauben, sonst kommt das Gerät nicht an das Video
- **Offline und Sync:**
  - Fortschritt, „gesehen“, Favoriten und Bewertungen werden lokal gemerkt und beim Wiederverbinden zum Server übertragen
  - ist der Server wieder erreichbar (z. B. kurz nach dem Hochfahren, wenn das VPN noch verbindet), lädt die Seite von selbst neu
  - Konflikt: nachfragen oder „weiterer Fortschritt gewinnt“
  - Sync-Protokoll
- **Sonstiges:**
  - Kalender, Statistik, Server-Verwaltung (für Admins)
  - Discord-Status, auch beim Schauen im Browser oder auf anderen Geräten (Flimmer im Tray)
  - Benachrichtigungen bei neuen Folgen, Start mit Windows im Hintergrund
  - Tray-Symbol (Schließen mit X lässt Flimmer im Tray weiterlaufen, Minimieren bleibt in der Taskleiste), Controller-Steuerung, TV-Modus (F11)
  - Deutsch/Englisch
- **Plugins** (ab 0.4.0): Plugins aus einer Datei oder aus Plugin-Listen (Repositorys), mit Katalog, Updates,
  Einstellungsseiten, Schutz vor Abstürzen und Start ohne Plugins

## Datenschutz

- Die Podcast-Suche fragt das öffentliche Apple-Podcast-Verzeichnis (`itunes.apple.com`) mit dem Suchwort ab. Wer eine RSS-Adresse direkt einfügt, braucht die Suche nicht.
- Beim Abspielen auf einem Gerät öffnet Flimmer einen kleinen Webserver im Heimnetz. Jede Adresse enthält einen zufälligen Schlüssel, nur das gewählte Gerät bekommt ihn.
- Podcast-Feeds und -Folgen lädt Flimmer direkt von der Adresse des Podcasts, nicht über den Jellyfin-Server.
- Plugin-Listen fragt Flimmer nur ab, wenn du selbst eine eingetragen hast (beim Start einmal, um Updates zu melden).
  Was ein installiertes Plugin ins Internet schickt, entscheidet das Plugin.
