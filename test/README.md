# Test-Server für Flimmer

Ein **eigener** Jellyfin nur zum Testen: Port **8198**, alle Daten in `test\jf-data`.
Der echte Jellyfin-Server (Port 8096, `C:\ProgramData\Jellyfin\Server`) wird nie angefasst.

Alle Befehle im Ordner `Desktop\Flimmer\flimmer` ausführen.

## Starten / Stoppen

```powershell
python -I test\jf_test.py start     # startet den Test-Server im Hintergrund
python -I test\jf_test.py status    # läuft er?
python -I test\jf_test.py stop      # beendet NUR diesen Test-Server
```

Dann im Browser: <http://127.0.0.1:8198> – oder im Flimmer-Client als Server `http://127.0.0.1:8198` eintragen.

## Anmelden

Die Test-Konten (nur für diesen Test-Server) stehen in `test\test-user.json`:

- `user` – normaler Benutzer **tester** (zum Testen des Clients)
- `admin` – Administrator **admin** (Dashboard, Plugin-Einstellungen)

## Neu aufsetzen

```powershell
python -I test\make_media.py                  # Testvideos erzeugen (ffmpeg), ca. 45 MB
powershell -ExecutionPolicy Bypass -File server-plugin\build.ps1
python -I test\jf_test.py stop
python -I test\jf_test.py all                 # leerer Datenordner + Start + Einrichtung + Scan
python -I -X utf8 test\api_test.py            # alle /Flimmer-Endpunkte prüfen
```

Neues Plugin ausprobieren ohne alles neu aufzusetzen: `build.ps1`, dann
`python -I test\jf_test.py stop`, `python -I test\jf_test.py copy`, `python -I test\jf_test.py start`.

## Testvideos

- Serie **One Piece (1999)**: Staffel 1 (3 Folgen) und Staffel 2 (2 Folgen)
- Serie **Die Simpsons (1989)**: S01E01 und S38E12 (läuft gerade → erscheint im Kalender als „vorhanden“)
- Filme **Your Name. (2016)**, **Suzume (2022)** und **Testfilm Eins (2023)** (ohne TMDb-Treffer)

Jedes Video hat zwei Tonspuren (Japanisch + Deutsch), zwei Untertitel (ASS Deutsch + SRT Englisch) und Kapitel.
Der Bildinhalt ist ein Testbild mit Titel und Zeitanzeige.
