# Flimmer – eigener Jellyfin-Client für Windows

Flimmer ist ein Windows-Programm (WPF, .NET 10) für einen bestehenden Jellyfin-Server, mit Offline-Downloads.
Es gibt keinen eigenen Server: Du meldest dich mit deinem Jellyfin-Konto an, per Benutzername/Passwort oder Quick Connect.
Zusätzlich gibt es das Server-Plugin **Flimmer Companion**. Es liefert Trailer aus offiziellen Quellen,
den Kalender (TMDb), Statistiken, Discord-Bilder und den Abgleich von Einstellungen und Offline-Wiedergaben.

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
2. **offline**: Der Test-Server wird gestoppt. Geprüft werden die lokale Wiedergabe, gespeicherter Fortschritt, „gesehen“ und Favorit.
3. **sync**: Der Server startet wieder. Prüft, ob Fortschritt, „gesehen“, Favorit und Offline-Sitzungen beim Server ankommen und ob der Konflikt-Fall richtig entschieden wird.

Er benutzt das Wegwerf-Profil `test\client-home`.

Die Oberfläche mit Test-Profil direkt auf einer Seite öffnen (nur wenn `FLIMMER_HOME` gesetzt ist):
`FLIMMER_DEBUG_PAGE` = `search`, `downloads`, `settings`, `calendar`, `stats`, `admin`, `details:Name`, `play:Name` oder `mini:Name`.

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

- Musik (Fragen 151–165), Live-TV, Fotos, Bücher, SyncPlay
- Installer und Auto-Update über GitHub-Releases (Code für das Update ist schon da)
- Das Plugin-Repository für Jellyfin: `https://raw.githubusercontent.com/ErikEdits/Flimmer/main/server-plugin/manifest.json`
