# Flimmer – eigener Jellyfin-Client für Windows

Flimmer ist ein Windows-Programm (WPF, .NET 10) für einen bestehenden Jellyfin-Server, mit Offline-Downloads.
Es gibt keinen eigenen Server: Du meldest dich mit deinem Jellyfin-Konto an, per Benutzername/Passwort oder Quick Connect.
Zusätzlich gibt es das Server-Plugin **Flimmer Companion**. Es liefert Trailer aus offiziellen Quellen,
den Kalender (TMDb), Statistiken, Discord-Bilder und den Abgleich von Einstellungen und Offline-Wiedergaben.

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
[Release plugin-v1.0.0.0](https://github.com/ErikEdits/Flimmer/releases/tag/plugin-v1.0.0.0) herunterladen und entpacken.
Den Inhalt nach `C:\ProgramData\Jellyfin\Server\plugins\Flimmer Companion_1.0.0.0\` kopieren (braucht Admin-Rechte),
dann Jellyfin neu starten.

### Schritt 2: Plugin einstellen (optional)

Dashboard → Plugins → **Flimmer Companion** anklicken:

| Einstellung | Wofür |
|---|---|
| Eigener TMDb-API-Schlüssel | Leer lassen = Jellyfins eingebauter TMDb-Zugang wird benutzt (reicht normalerweise). |
| Discord-Anwendungs-ID | Damit in Discord „schaut *Serie* auf Jellyfin“ mit Titelbild erscheint (siehe unten). |
| Jellyseerr-Adresse | Falls du Jellyseerr nutzt. |
| Kalender: Tage im Voraus | Standard 30, höchstens 90. |
| Trailer / Kalender / Statistiken | einzeln abschaltbar. |

**Discord-Anwendungs-ID besorgen:**

1. <https://discord.com/developers/applications> öffnen und mit deinem Discord-Konto anmelden.
2. **New Application** anlegen und als Namen `Jellyfin` eingeben. Den Namen zeigt Discord nachher als „Schaut Jellyfin“ an.
3. Die **Application ID** kopieren und im Plugin eintragen. Bilder musst du nicht hochladen, die Poster kommen automatisch.
4. In Flimmer unter *Einstellungen → Allgemein* ist „Discord-Status“ an, sobald die Discord-App am PC läuft.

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

## Ordner

| Ordner | Inhalt |
|---|---|
| `client\Flimmer` | der Windows-Client |
| `client\third_party\mpv` | `libmpv-2.dll` (Player, shinchiro-Build 20261210, 123 MB – nicht ins Git) |
| `server-plugin` | Jellyfin-Plugin „Flimmer Companion“ + `manifest.json` fürs Repository |
| `test` | eigener Test-Jellyfin (Port 8198) + Testvideos + Selbsttests |

## Lizenz

Der Code steht unter der MIT-Lizenz (siehe `LICENSE`).
`libmpv-2.dll` wird nicht mitgeliefert, sie hat ihre eigene Lizenz (mpv: GPL/LGPL).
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
3. **sync**: Der Server startet wieder. Prüft, ob Fortschritt, „gesehen“, Favorit und Offline-Sitzungen beim Server ankommen und ob der Konflikt-Fall richtig entschieden wird.

Er benutzt das Wegwerf-Profil `test\client-home`.

Die Oberfläche mit Test-Profil direkt auf einer Seite öffnen (nur wenn `FLIMMER_HOME` gesetzt ist):
`FLIMMER_DEBUG_PAGE` = `search`, `downloads`, `settings`, `calendar`, `stats`, `admin`, `music`, `details:Name`, `play:Name`, `mini:Name`, `playmusic:Album` oder `nowplaying:Album|queue/lyrics/eq`.

Testmusik (erfundene Namen, reine Testtöne) erzeugt `python -I test\make_media.py --music`; eine neue Bibliothek auf einem bestehenden Test-Server legt `python -I test\jf_test.py libraries` an.

## Was der Client kann (Stand 0.1.0)

- **Anmelden:**
  - Server im Heimnetz finden (UDP), Anmeldung per Passwort oder Quick Connect
  - mehrere Server und Profile, PIN pro Profil
  - automatischer Wechsel zwischen LAN- und Internet-Adresse
- **Startseite und Bibliothek:**
  - Startseite mit Banner, Weiterschauen, Als Nächstes, Favoriten und „Neu in …“; Reihen in den Einstellungen sortierbar
  - Bibliothek mit Sortierung, Filtern, A–Z, Raster/Liste und Postergröße
  - Suche nach Titeln und Personen, Favoriten, Verlauf
- **Detailseite:** Staffeln, Folgen, Kapitel, Besetzung, ähnliche Titel, Versionen, technische Infos, offizielle Trailer.
- **Player (libmpv, direkt im Hauptfenster):**
  - Vorpuffern mit einstellbarer Wartezeit, Puffer-Vorrat (z. B. 120 s) und **Vorladen der nächsten Folge**, sobald die laufende Folge komplett im Puffer ist
  - Intro/Abspann überspringen, nächste Folge mit Countdown, „Schaust du noch?“
  - Untertitel- und Tonspur-Logik (z. B. japanischer Ton → deutsche Untertitel), Trickplay-Vorschau
  - Geschwindigkeit, Qualität, Versatz für Ton und Untertitel, Statistik, Screenshot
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
- **Offline und Sync:**
  - Fortschritt, „gesehen“, Favoriten und Bewertungen werden lokal gemerkt und beim Wiederverbinden zum Server übertragen
  - Konflikt: nachfragen oder „weiterer Fortschritt gewinnt“
  - Sync-Protokoll
- **Sonstiges:**
  - Kalender, Statistik, Server-Verwaltung (für Admins)
  - Discord-Status, Benachrichtigungen bei neuen Folgen
  - Tray-Symbol, Controller-Steuerung, TV-Modus (F11)
  - Deutsch/Englisch

## Noch offen

- Podcasts, Live-TV, Fotos, Bücher, SyncPlay
