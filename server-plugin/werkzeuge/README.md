# Flimmer Werkzeuge – Jellyfin-Plugin

Mit diesem Plugin startest du eigene Programme und Skripte direkt im Jellyfin-Dashboard.
Ein typisches Beispiel ist ein Downloader mit yt-dlp, der Dateien in einen Ordner deiner Bibliothek lädt.

So funktioniert es:

1. Du legst die Programme in einen Ordner auf dem Server, z. B. per FileZilla.
2. Im Dashboard unter **Werkzeuge** wählst du ein Programm und einen Zielordner.
3. Du gibst eine Eingabe ein, z. B. einen Link, und drückst **Starten**.

Das Programm läuft in einer echten Konsole im Browser. Du kannst tippen, Fragen beantworten, Pfeiltasten benutzen
und Fortschrittsbalken sehen. Öffnet ein Programm eine eigene Weboberfläche auf einem Port, zeigt das Plugin sie
gleich darunter an. Die Seite wird durch Jellyfin durchgereicht, du musst also keinen Port freigeben.

Das Plugin ist unabhängig von Flimmer Companion. Es läuft auf Jellyfin 12.4 unter Linux und Windows.

## Installieren

Das Plugin kommt aus demselben Repository wie Flimmer Companion:

1. Öffne im Dashboard **Plugins** → **Repositorys** → **+**.
2. Trage diese Adresse ein (falls sie noch nicht da ist):
   ```
   https://raw.githubusercontent.com/ErikEdits/Flimmer/main/server-plugin/manifest.json
   ```
3. Wähle im **Katalog** „Flimmer Werkzeuge“ und dann **Installieren**.
4. Starte Jellyfin neu.

Danach steht links im Dashboard der Eintrag **Werkzeuge**.

## Einrichten

Öffne **Werkzeuge** und dann den Reiter **Einstellungen**.

| Einstellung | Wofür |
|---|---|
| Werkzeug-Ordner | Hier liegen die Programme und Skripte. Lässt du das Feld leer, wird der Standardordner im Jellyfin-Datenordner benutzt. Unter Linux ist das meist `/var/lib/jellyfin/data/flimmer-werkzeuge`. Der genaue Pfad steht unter dem Feld. |
| Zielordner | Hier dürfen die Programme laufen und Dateien ablegen. Jeder Zielordner hat einen Namen und einen Pfad, so wie der Server ihn sieht. **Ordner der Bibliotheken übernehmen** trägt die Ordner deiner Bibliotheken ein. |
| Auffangordner | Speichert ein Programm in seinen eigenen Download-Ordner, verschiebt das Plugin die neuen Dateien nach dem Lauf in den Zielordner (siehe unten). |
| Bibliothek nach dem Lauf scannen | Liegt der Zielordner in einer Bibliothek, sucht Jellyfin nach dem Lauf nach neuen Dateien. |

### Dateien hochladen (Linux)

Jellyfin läuft unter Linux meist als eigener Benutzer `jellyfin`. Daraus folgen drei Regeln:

- Der Benutzer `jellyfin` muss den Werkzeug-Ordner lesen können.
- Er muss in die Zielordner schreiben dürfen.
- Ein Programm (keine Skriptdatei) muss ausführbar sein.

Lädst du per FileZilla mit einem anderen Benutzer hoch, gehören die Dateien diesem Benutzer.
Das Plugin versucht, Programme selbst ausführbar zu machen. Klappt das nicht, setzt du die Rechte selbst:
In FileZilla mit Rechtsklick → **Dateiberechtigungen** → `755`. Per SSH geht es so:

```
chmod 755 /var/lib/jellyfin/data/flimmer-werkzeuge/meinprogramm
```

Skripte mit einer `#!`-Zeile (z. B. `#!/usr/bin/env python3`) startet das Plugin notfalls über den Interpreter.
Dafür brauchen sie kein Ausführungsrecht.

## Welche Dateien erkannt werden

Das Plugin sucht im Werkzeug-Ordner nach allem, was sich starten lässt. Unterordner, versteckte Dateien
(Name beginnt mit `.`) und Dateien wie `.txt`, `.json` oder Bilder zeigt es nicht an.

| Datei | Linux | Windows |
|---|---|---|
| Programme | ja (ELF), Windows-`.exe` nur mit wine | `.exe`, `.com` |
| Shell-Skripte | `.sh` und alles mit `#!`-Zeile | `.bat`, `.cmd` |
| Python | `.py` (braucht `python3`) | `.py` (braucht Python) |
| PowerShell | `.ps1` (braucht `pwsh`) | `.ps1` |
| Weitere | `.js` (node), `.jar` (java), `.pl`, `.rb`, `.php` | dieselben |

Fehlt der nötige Interpreter oder passt ein Programm nicht zum System, steht das in Rot unter dem Eintrag.
Ein Beispiel ist ein Linux-Programm auf einem Windows-Server. Nach dem Hochladen drückst du **Neu einlesen**.

## Starten

- **Zielordner:** Das Programm läuft in diesem Ordner. Was es dort speichert, landet also in diesem Ordner.
  Den Pfad bekommt es außerdem in der Umgebungsvariable `FLIMMER_ZIEL`. Zu ffmpeg siehe unten.
- **Eingabe:** Sie geht als Argumente an das Programm. Leerzeichen trennen die Argumente, „Anführungszeichen“
  halten zusammen. `{ziel}` wird durch den Pfad des Zielordners ersetzt, z. B.:
  ```
  https://www.youtube.com/watch?v=... -o "{ziel}/%(title)s.%(ext)s"
  ```
  Lässt du die Eingabe leer, startet das Programm ohne Argumente. Fragt es dann selbst etwas,
  antwortest du unten in der Konsole.
- Du kannst mehrere Programme gleichzeitig laufen lassen, auch dasselbe mehrmals.
- Unter **Läufe** stehen die laufenden und die letzten 40 beendeten Läufe. Dort kannst du jeden Lauf
  **Anzeigen**, **Stoppen**, **Nochmal** starten oder **Entfernen**.
- Läufe laufen weiter, wenn du die Seite schließt. Ein Neustart von Jellyfin beendet sie.
- **Großansicht** macht die Konsole groß.

## Auffangordner (ab 1.0.2)

Manche Programme speichern nicht im Zielordner, sondern immer in ihrem eigenen Download-Ordner.
Unter Linux ist das meist `/var/lib/jellyfin/Downloads`, der Download-Ordner des Benutzers `jellyfin`.
Was dort während eines Laufs neu dazukommt, verschiebt das Plugin nach dem Lauf in den gewählten Zielordner.

- Unterordner bleiben erhalten. Gibt es eine Datei im Zielordner schon, bekommt die neue ein „(2)“ an den Namen.
- Das klappt auch zwischen zwei Platten, z. B. von `/var/lib/...` nach `/mnt/...`.
- Unfertige Dateien (`.part`, `.tmp`, `.ytdl` …) und Dateien, die vor dem Lauf schon da waren, bleiben liegen.
- Gestoppte Läufe verschieben nichts.
- In der Konsole steht, welche Dateien verschoben wurden. Danach wird wie gewohnt die Bibliothek gescannt.
- Läuft noch ein anderes Programm, wartet das Plugin kurz. Dateien, in die noch geschrieben wird, bleiben für das andere Programm liegen.

Einstellen kannst du das unter **Einstellungen → Auffangordner**: an- und abschalten und einen anderen Ordner eintragen.
Unter Windows gibt es keine Vorgabe, weil Jellyfin dort oft unter deinem eigenen Konto läuft und sonst deine
Browser-Downloads verschoben würden. Dort trägst du den Ordner selbst ein.
Programme bekommen den Auffangordner in der Umgebungsvariable `FLIMMER_AUFFANG`.

## ffmpeg

Viele Programme brauchen ffmpeg, z. B. yt-dlp zum Zusammenfügen von Bild und Ton. Das Plugin gibt jedem Programm
das ffmpeg mit, das Jellyfin selbst benutzt (ab Version 1.0.1). Du musst also nichts extra installieren.
Es ist egal, wo dieses ffmpeg liegt, auch auf einer anderen Platte.

- Programme, die einfach `ffmpeg` aufrufen, finden es über den Suchpfad (`PATH`).
- Ist auf dem Server zusätzlich ein eigenes ffmpeg installiert, hat dieses Vorrang.
- Der volle Pfad steht außerdem in den Umgebungsvariablen `FLIMMER_FFMPEG` und `FLIMMER_FFPROBE`,
  z. B. für `yt-dlp --ffmpeg-location "$FLIMMER_FFMPEG"`.

Welches ffmpeg die Programme bekommen, steht auf der Seite **Starten** unter dem Werkzeug-Ordner.

## Weboberfläche eines Programms

Manche Programme öffnen eine eigene Seite auf einem Port, z. B. `http://localhost:8080`.
Das Plugin findet diesen Port selbst und zeigt die Seite unter der Konsole an. Lauscht das Programm auf mehreren
Ports, wählst du einen aus. Wird nichts erkannt, kannst du den Port auch von Hand eintragen.

Die Seite kommt über Jellyfin, deshalb funktioniert sie auch über VPN oder von außen, ohne dass du einen Port freigibst.
Die Adresse enthält einen zufälligen Schlüssel und gilt nur, solange das Programm läuft.
**In neuem Tab öffnen** zeigt die Seite ohne das Dashboard.

Gut funktionieren normale Seiten, Bilder, CSS, Formulare, API-Aufrufe und WebSockets.
Sehr ungewöhnlich gebaute Seiten können Fehler zeigen. Dann hilft oft **In neuem Tab öffnen**.

## Sicherheit

- Nur Admins sehen die Seite und können Programme starten.
- Die Programme laufen mit den Rechten des Jellyfin-Servers. Lege nur Programme in den Ordner, denen du vertraust.
- Programme dürfen nur in den eingetragenen Zielordnern laufen.
- Die Adresse einer Weboberfläche funktioniert ohne Anmeldung, solange das Programm läuft.
  Der Schlüssel in der Adresse ist der Schutz, gib sie also nicht weiter.

## Wenn etwas nicht geht

- Steht hinter dem Lauf **ohne Terminal**, konnte das Plugin keine echte Konsole öffnen.
  Einfache Programme laufen trotzdem, nur Pfeiltasten und Menüs gehen dann nicht.
- Im Jellyfin-Log beginnen die Zeilen des Plugins mit `Werkzeuge:`.
  Dort steht, welches Programm wie gestartet wurde und warum etwas nicht klappt.
- Ein Programm wird nicht angezeigt? Prüfe die Dateiendung und drücke **Neu einlesen**.

## Lizenz

Code: Apache 2.0, wie das ganze Flimmer-Repository (Version 1.0.2.0 und älter: MIT).
Die Konsole im Browser nutzt [xterm.js](https://github.com/xtermjs/xterm.js) (MIT, siehe `Assets/LICENSE-xterm.txt` im Projekt).

## Bauen

```powershell
powershell -ExecutionPolicy Bypass -File ..\build.ps1 -Plugin werkzeuge
```

Das baut `Jellyfin.Plugin.FlimmerTools`, packt `dist\flimmer-werkzeuge_<version>.zip` und trägt das Paket in
`manifest.json` ein. Der Eintrag von Flimmer Companion bleibt dabei unverändert.
Das Release dazu bekommt den Tag `werkzeuge-v<version>`.
Testen: `python -I test\tools_test.py` gegen den Test-Jellyfin auf Port 8198.
