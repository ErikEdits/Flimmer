"""Generates small dummy test media for the Flimmer test server (needs ffmpeg on PATH).

Every video has two audio tracks (jpn + ger), two subtitle tracks (ASS ger + SRT eng) and chapters,
so the client can test track switching, subtitle styles and chapter skipping.
Folder names carry real TMDb ids so trailers, calendar and posters have data to return.

Usage:  python -I test/make_media.py          (skips files that already exist)
        python -I test/make_media.py --music  (only the music library)
        python -I test/make_media.py --extra  (only photos, books and live TV)
        python -I test/make_media.py --force  (rebuild everything)
"""
import os
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
MEDIA = os.path.join(HERE, "media")
FONT = "C\\:/Windows/Fonts/arial.ttf"

# (library, folder, season folder or None, file name, label, seconds)
SERIES = "One Piece (1999) [tmdbid-37854]"
SIMPSONS = "The Simpsons (1989) [tmdbid-456]"
ITEMS = [
    ("Serien", SERIES, "Season 01", "One Piece S01E01.mkv", "One Piece S01E01", 60),
    ("Serien", SERIES, "Season 01", "One Piece S01E02.mkv", "One Piece S01E02", 60),
    ("Serien", SERIES, "Season 01", "One Piece S01E03.mkv", "One Piece S01E03", 60),
    ("Serien", SERIES, "Season 02", "One Piece S02E01.mkv", "One Piece S02E01", 60),
    ("Serien", SERIES, "Season 02", "One Piece S02E02.mkv", "One Piece S02E02", 60),
    ("Serien", SIMPSONS, "Season 01", "The Simpsons S01E01.mkv", "The Simpsons S01E01", 45),
    # Aired 2026-12-20 on TMDb: shows up in the calendar as "inLibrary": true (while it is in the date range).
    ("Serien", SIMPSONS, "Season 38", "The Simpsons S38E12.mkv", "The Simpsons S38E12", 30),
    ("Filme", "Your Name. (2016) [tmdbid-372058]", None, "Your Name. (2016).mkv", "Your Name", 90),
    ("Filme", "Suzume (2022) [tmdbid-916224]", None, "Suzume (2022).mkv", "Suzume", 90),
    ("Filme", "Testfilm Eins (2023)", None, "Testfilm Eins (2023).mkv", "Testfilm Eins", 90),
]


def ts(sec, ass=False):
    h, rem = divmod(sec, 3600)
    m, s = divmod(rem, 60)
    if ass:
        return f"{h}:{m:02d}:{s:02d}.00"
    return f"{h:02d}:{m:02d}:{s:02d},000"


def write_subs(tmp, label, seconds):
    ass = os.path.join(tmp, "de.ass")
    srt = os.path.join(tmp, "en.srt")
    lines_ass = [
        "[Script Info]", "ScriptType: v4.00+", "PlayResX: 640", "PlayResY: 360", "",
        "[V4+ Styles]",
        "Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, "
        "Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding",
        "Style: Default,Arial,26,&H0000FFFF,&H000000FF,&H00000000,&H80000000,-1,0,0,0,100,100,0,0,1,2,1,2,20,20,20,1",
        "Style: Sign,Arial,20,&H00FFFFFF,&H000000FF,&H00800000,&H80000000,0,-1,0,0,100,100,0,0,1,2,0,8,20,20,20,1",
        "", "[Events]",
        "Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text",
    ]
    srt_lines = []
    n = 1
    for start in range(2, seconds - 2, 6):
        end = start + 4
        lines_ass.append(f"Dialogue: 0,{ts(start, True)},{ts(end, True)},Default,,0,0,0,,{label} - deutscher Untertitel bei {start} s")
        if start % 12 == 2:
            lines_ass.append(f"Dialogue: 0,{ts(start, True)},{ts(end, True)},Sign,,0,0,0,,{{\\pos(320,40)}}Schild-Text (ASS-Stil)")
        srt_lines += [str(n), f"{ts(start)} --> {ts(end)}", f"{label} - English subtitle at {start} s", ""]
        n += 1
    with open(ass, "w", encoding="utf-8") as f:
        f.write("\n".join(lines_ass) + "\n")
    with open(srt, "w", encoding="utf-8") as f:
        f.write("\n".join(srt_lines) + "\n")
    return ass, srt


def write_chapters(tmp, seconds):
    path = os.path.join(tmp, "chapters.txt")
    marks = [(0, "Intro"), (min(10, seconds // 4), "Opening"), (seconds // 3, "Teil A"), (2 * seconds // 3, "Teil B"), (seconds - 8, "Ending")]
    out = [";FFMETADATA1"]
    for i, (start, title) in enumerate(marks):
        end = marks[i + 1][0] if i + 1 < len(marks) else seconds
        out += ["[CHAPTER]", "TIMEBASE=1/1000", f"START={start * 1000}", f"END={end * 1000}", f"title={title}"]
    with open(path, "w", encoding="utf-8") as f:
        f.write("\n".join(out) + "\n")
    return path


def make(path, label, seconds):
    with tempfile.TemporaryDirectory() as tmp:
        ass, srt = write_subs(tmp, label, seconds)
        chapters = write_chapters(tmp, seconds)
        vf = (f"drawtext=fontfile='{FONT}':text='{label}':fontsize=40:fontcolor=white:x=20:y=20:box=1:boxcolor=black@0.6,"
              f"drawtext=fontfile='{FONT}':text='%{{pts\\:hms}}':fontsize=32:fontcolor=yellow:x=20:y=h-60:box=1:boxcolor=black@0.6")
        cmd = [
            "ffmpeg", "-hide_banner", "-loglevel", "error", "-y",
            "-f", "lavfi", "-i", f"testsrc2=size=640x360:rate=24:duration={seconds}",
            "-f", "lavfi", "-i", f"sine=frequency=440:beep_factor=2:duration={seconds}",
            "-f", "lavfi", "-i", f"sine=frequency=660:beep_factor=3:duration={seconds}",
            "-i", ass, "-i", srt, "-i", chapters,
            "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:s", "-map", "4:s",
            "-map_chapters", "5", "-map_metadata", "-1",
            "-vf", vf,
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "30", "-pix_fmt", "yuv420p", "-g", "48",
            "-c:a", "aac", "-b:a", "64k", "-ac", "2",
            "-c:s:0", "ass", "-c:s:1", "srt",
            "-metadata", f"title={label}",
            "-metadata:s:a:0", "language=jpn", "-metadata:s:a:0", "title=Japanisch",
            "-metadata:s:a:1", "language=ger", "-metadata:s:a:1", "title=Deutsch",
            "-metadata:s:s:0", "language=ger", "-metadata:s:s:0", "title=Deutsch (ASS)",
            "-metadata:s:s:1", "language=eng", "-metadata:s:s:1", "title=English",
            "-disposition:a:0", "default", "-disposition:a:1", "0",
            "-disposition:s:0", "0", "-disposition:s:1", "0",
            path,
        ]
        subprocess.run(cmd, check=True)


# Music: (artist, album, year, genre, cover colour, ext, [(track, title, seconds, frequency)])
# Plain test tones; the names are made up. One track gets an .lrc file with made-up lines for the lyrics view.
MUSIC = [
    ("Nachtfalter", "Neonregen", 2024, "Synthpop", "0x5B2A86", "flac", [
        (1, "Lichter der Stadt", 32, 330), (2, "Regen auf Glas", 28, 392), (3, "Mitternachtszug", 30, 440), (4, "Morgengrau", 26, 494)]),
    ("Kirschblüten-Orchester", "Frühlingsluft", 2022, "Klassik", "0xC2456E", "mp3", [
        (1, "Erste Knospe", 30, 262), (2, "Wind im Garten", 27, 294), (3, "Abendrot", 29, 349)]),
]
LYRICS = [
    (2, "Die Lichter gehen an"), (6, "jede Straße summt ein Lied"), (10, "wir laufen durch die Nacht"),
    (14, "bis der Himmel blau wird"), (18, "Lichter der Stadt"), (22, "leuchten nur für uns"), (26, "(Instrumental)"),
]


def make_music(force):
    total = 0
    for artist, album, year, genre, colour, ext, tracks in MUSIC:
        d = os.path.join(MEDIA, "Musik", artist, f"{album} ({year})")
        os.makedirs(d, exist_ok=True)
        cover = os.path.join(d, "folder.jpg")
        if force or not os.path.exists(cover):
            vf = (f"drawtext=fontfile='{FONT}':text='{album}':fontsize=54:fontcolor=white:x=(w-tw)/2:y=(h-th)/2-30,"
                  f"drawtext=fontfile='{FONT}':text='{artist}':fontsize=30:fontcolor=white@0.8:x=(w-tw)/2:y=(h-th)/2+40")
            subprocess.run(["ffmpeg", "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", f"color=c={colour}:s=600x600",
                            "-vf", vf, "-frames:v", "1", cover], check=True)
        for no, title, seconds, freq in tracks:
            path = os.path.join(d, f"{no:02d} - {title}.{ext}")
            if force or not os.path.exists(path):
                print("making", os.path.relpath(path, MEDIA))
                codec = ["-c:a", "flac"] if ext == "flac" else ["-c:a", "libmp3lame", "-b:a", "128k", "-id3v2_version", "3"]
                subprocess.run([
                    "ffmpeg", "-hide_banner", "-loglevel", "error", "-y",
                    "-f", "lavfi", "-i", f"sine=frequency={freq}:duration={seconds}",
                    "-f", "lavfi", "-i", f"sine=frequency={freq * 1.5}:duration={seconds}",
                    "-filter_complex", "[0][1]amix=inputs=2,volume=0.5,afade=t=in:d=0.5[a]", "-map", "[a]", "-ac", "2", "-ar", "44100",
                    *codec,
                    "-metadata", f"title={title}", "-metadata", f"artist={artist}", "-metadata", f"album_artist={artist}",
                    "-metadata", f"album={album}", "-metadata", f"track={no}/{len(tracks)}", "-metadata", f"date={year}",
                    "-metadata", f"genre={genre}", path], check=True)
            if no == 1 and artist == "Nachtfalter":
                lrc = os.path.splitext(path)[0] + ".lrc"
                with open(lrc, "w", encoding="utf-8") as f:
                    f.write(f"[ti:{title}]\n[ar:{artist}]\n[al:{album}]\n")
                    f.writelines(f"[00:{t:02d}.00]{line}\n" for t, line in LYRICS)
            total += os.path.getsize(path)
    return total


# ---------------------------------------------------------------- photos, books, live TV (all made-up test content)

PHOTOS = [("Urlaub 2025", ["Strand", "Leuchtturm", "Hafen", "Sonnenuntergang", "Düne", "Möwe"]), ("Garten", ["Tulpen", "Apfelbaum", "Teich"])]
COLOURS = ["0x2E86AB", "0xF18F01", "0xC73E1D", "0x3B1F2B", "0x6A994E", "0x8E7DBE", "0xE9C46A", "0x264653", "0xE76F51"]


def ff(*args):
    subprocess.run(["ffmpeg", "-hide_banner", "-loglevel", "error", "-y", *args], check=True)


def card(path, colour, title, sub, size="1600x1067"):
    vf = (f"drawtext=fontfile='{FONT}':text='{title}':fontsize=96:fontcolor=white:x=(w-tw)/2:y=(h-th)/2-40,"
          f"drawtext=fontfile='{FONT}':text='{sub}':fontsize=40:fontcolor=white@0.8:x=(w-tw)/2:y=(h-th)/2+70")
    ff("-f", "lavfi", "-i", f"color=c={colour}:s={size}", "-vf", vf, "-frames:v", "1", "-q:v", "3", path)


def make_photos(force):
    n = 0
    for album, names in PHOTOS:
        d = os.path.join(MEDIA, "Fotos", album)
        os.makedirs(d, exist_ok=True)
        for i, name in enumerate(names):
            path = os.path.join(d, f"{i + 1:02d} {name}.jpg")
            if force or not os.path.exists(path):
                card(path, COLOURS[(n + i) % len(COLOURS)], name, album)
        n += len(names)


EPUB_CHAPTERS = [
    ("Kapitel 1: Der Anfang", ["Es war einmal ein kleiner Testtext.", "Er wohnte in einer EPUB-Datei und wartete darauf, gelesen zu werden."]),
    ("Kapitel 2: Die Mitte", ["In der Mitte passierte nicht viel.", "Dafür gab es genug Absätze, um das Blättern zu prüfen."] * 6),
    ("Kapitel 3: Das Ende", ["Am Ende war der Testtext zufrieden.", "Der Lesefortschritt wurde gespeichert. Ende."]),
]


def make_epub(path):
    import zipfile
    from xml.sax.saxutils import escape
    with zipfile.ZipFile(path, "w") as z:
        z.writestr(zipfile.ZipInfo("mimetype"), "application/epub+zip", compress_type=zipfile.ZIP_STORED)
        z.writestr("META-INF/container.xml", '<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">'
                   '<rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>')
        items, spine = [], []
        for i, (title, paras) in enumerate(EPUB_CHAPTERS):
            body = "".join(f"<p>{escape(p)}</p>" for p in paras)
            z.writestr(f"OEBPS/ch{i + 1}.xhtml", f'<?xml version="1.0" encoding="utf-8"?><html xmlns="http://www.w3.org/1999/xhtml"><head><title>{escape(title)}</title></head>'
                       f"<body><h1>{escape(title)}</h1>{body}</body></html>")
            items.append(f'<item id="ch{i + 1}" href="ch{i + 1}.xhtml" media-type="application/xhtml+xml"/>')
            spine.append(f'<itemref idref="ch{i + 1}"/>')
        z.writestr("OEBPS/content.opf", '<?xml version="1.0" encoding="utf-8"?><package xmlns="http://www.idpf.org/2007/opf" version="2.0" unique-identifier="id">'
                   '<metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>Das Testbuch</dc:title><dc:creator>Flimmer Test</dc:creator>'
                   '<dc:language>de</dc:language><dc:identifier id="id">flimmer-testbuch</dc:identifier></metadata>'
                   f'<manifest>{"".join(items)}</manifest><spine>{"".join(spine)}</spine></package>')


def make_pdf(path, pages):
    """A tiny hand-written PDF (no extra Python packages needed)."""
    objs = ["<< /Type /Catalog /Pages 2 0 R >>", None, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"]
    kids = []
    for i, text in enumerate(pages):
        stream = f"BT /F1 36 Tf 72 700 Td ({text}) Tj ET BT /F1 18 Tf 72 640 Td (Seite {i + 1} von {len(pages)}) Tj ET"
        objs.append(f"<< /Length {len(stream)} >>\nstream\n{stream}\nendstream")
        objs.append(f"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {len(objs)} 0 R >>")
        kids.append(f"{len(objs)} 0 R")
    objs[1] = f"<< /Type /Pages /Kids [{' '.join(kids)}] /Count {len(kids)} >>"
    out, offsets = "%PDF-1.4\n", []
    for n, o in enumerate(objs, 1):
        offsets.append(len(out.encode("latin-1")))
        out += f"{n} 0 obj\n{o}\nendobj\n"
    xref = len(out.encode("latin-1"))
    out += f"xref\n0 {len(objs) + 1}\n0000000000 65535 f \n" + "".join(f"{o:010d} 00000 n \n" for o in offsets)
    out += f"trailer\n<< /Size {len(objs) + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n"
    with open(path, "wb") as f:
        f.write(out.encode("latin-1"))


def make_books(force):
    import zipfile
    d = os.path.join(MEDIA, "Buecher")
    os.makedirs(d, exist_ok=True)
    epub = os.path.join(d, "Das Testbuch.epub")
    if force or not os.path.exists(epub):
        make_epub(epub)
    pdf = os.path.join(d, "Testheft.pdf")
    if force or not os.path.exists(pdf):
        make_pdf(pdf, ["Testheft", "Zweite Seite", "Dritte Seite", "Letzte Seite"])
    cbz = os.path.join(d, "Testcomic Band 1.cbz")
    if force or not os.path.exists(cbz):
        with tempfile.TemporaryDirectory() as tmp, zipfile.ZipFile(cbz, "w") as z:
            for i in range(6):
                page = os.path.join(tmp, f"{i + 1:03d}.jpg")
                card(page, COLOURS[i], f"Seite {i + 1}", "Testcomic Band 1", "1000x1500")
                z.write(page, f"{i + 1:03d}.jpg")


CHANNELS = [("1", "Flimmer Eins", 440), ("2", "Flimmer Zwei", 550), ("3", "Testkanal Natur", 660)]
SHOWS = ["Nachrichten", "Kochen mit Testdaten", "Natur pur", "Der Testfilm", "Quiz am Abend", "Wetter", "Dokumentation", "Spätprogramm"]


def make_livetv(force):
    """Three looping test channels (served by jf_test.py on port 8199) + an XMLTV guide for yesterday to tomorrow."""
    import datetime
    d = os.path.join(MEDIA, "LiveTV")
    os.makedirs(d, exist_ok=True)
    for no, name, freq in CHANNELS:
        ts = os.path.join(d, f"ch{no}.ts")
        if force or not os.path.exists(ts):
            ff("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=600", "-f", "lavfi", "-i", f"sine=frequency={freq}:duration=600",
               "-vf", f"drawtext=fontfile='{FONT}':text='{name}':fontsize=40:fontcolor=white:x=20:y=20:box=1:boxcolor=black@0.6,"
                      f"drawtext=fontfile='{FONT}':text='%{{localtime}}':fontsize=28:fontcolor=yellow:x=20:y=h-50:box=1:boxcolor=black@0.6",
               "-c:v", "libx264", "-preset", "veryfast", "-crf", "34", "-g", "50", "-c:a", "aac", "-b:a", "48k", "-f", "mpegts", ts)
    with open(os.path.join(d, "channels.m3u"), "w", encoding="utf-8") as f:
        f.write("#EXTM3U\n")
        for no, name, _ in CHANNELS:
            f.write(f'#EXTINF:-1 tvg-id="flimmer{no}" tvg-chno="{no}" tvg-name="{name}",{name}\nhttp://127.0.0.1:8199/ch{no}.ts\n')
    start = datetime.datetime.now(datetime.timezone.utc).replace(minute=0, second=0, microsecond=0) - datetime.timedelta(days=1)
    fmt = "%Y%m%d%H%M%S +0000"
    lines = ['<?xml version="1.0" encoding="UTF-8"?>', '<tv generator-info-name="flimmer-test">']
    for no, name, _ in CHANNELS:
        lines.append(f'<channel id="flimmer{no}"><display-name>{name}</display-name></channel>')
    for no, name, _ in CHANNELS:
        t = start
        k = int(no)
        while t < start + datetime.timedelta(days=3):
            dur = datetime.timedelta(minutes=30 if k % 3 else 60)
            show = SHOWS[k % len(SHOWS)]
            lines.append(f'<programme start="{t.strftime(fmt)}" stop="{(t + dur).strftime(fmt)}" channel="flimmer{no}"><title lang="de">{show}</title>'
                         f'<desc lang="de">{show} auf {name} (Testprogramm).</desc><category lang="de">{"Nachrichten" if show == "Nachrichten" else "Unterhaltung"}</category></programme>')
            t += dur
            k += 1
    lines.append("</tv>")
    with open(os.path.join(d, "guide.xml"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines))


PODCAST = ("Flimmer Testfunk", "Testredaktion", [
    ("Folge 3: Lauter Töne", 30, 880, "2026-12-20 18:00"),
    ("Folge 2: Mittlere Töne", 24, 660, "2026-12-13 18:00"),
    ("Folge 1: Der Anfang", 22, 440, "2026-12-06 18:00"),
])


def make_podcast(force):
    """A small RSS podcast (made-up test tones), served by the stream server: http://127.0.0.1:8199/podcast/feed.xml"""
    import datetime
    from email.utils import format_datetime
    from xml.sax.saxutils import escape
    d = os.path.join(MEDIA, "LiveTV", "podcast")
    os.makedirs(d, exist_ok=True)
    title, author, eps = PODCAST
    cover = os.path.join(d, "cover.jpg")
    if force or not os.path.exists(cover):
        card(cover, "0x5E3A87", "Testfunk", "Flimmer Podcast", "1400x1400")
    items = []
    for i, (name, sec, freq, when) in enumerate(eps):
        n = len(eps) - i
        mp3 = os.path.join(d, f"folge{n}.mp3")
        if force or not os.path.exists(mp3):
            ff("-f", "lavfi", "-i", f"sine=frequency={freq}:duration={sec}", "-c:a", "libmp3lame", "-b:a", "64k", mp3)
        dt = datetime.datetime.strptime(when, "%Y-%m-%d %H:%M").replace(tzinfo=datetime.timezone.utc)
        items.append(f"""<item><title>{escape(name)}</title><guid isPermaLink="false">flimmer-testfunk-{n}</guid><pubDate>{format_datetime(dt)}</pubDate>
<enclosure url="http://127.0.0.1:8199/podcast/folge{n}.mp3" length="{os.path.getsize(mp3)}" type="audio/mpeg"/><itunes:duration>00:00:{sec:02d}</itunes:duration>
<description>{escape(name)} – ein Test-Podcast mit Sinustönen.</description></item>""")
    rss = f"""<?xml version="1.0" encoding="UTF-8"?>
<rss version="2.0" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd"><channel><title>{title}</title><link>http://127.0.0.1:8199/podcast/</link>
<itunes:author>{author}</itunes:author><itunes:image href="http://127.0.0.1:8199/podcast/cover.jpg"/><description>Ein ausgedachter Podcast zum Testen von Flimmer.</description>
{"".join(items)}</channel></rss>"""
    with open(os.path.join(d, "feed.xml"), "w", encoding="utf-8") as f:
        f.write(rss)


def main():
    force = "--force" in sys.argv
    if "--extra" in sys.argv:
        make_photos(force)
        make_books(force)
        make_livetv(force)
        make_podcast(force)
        print("photos, books, live TV and podcast test data ready")
        return
    if "--music" in sys.argv:
        print(f"music: {make_music(force) / 1e6:.1f} MB")
        return
    total = 0
    for lib, folder, season, name, label, seconds in ITEMS:
        d = os.path.join(MEDIA, lib, folder, *( [season] if season else [] ))
        os.makedirs(d, exist_ok=True)
        path = os.path.join(d, name)
        if force or not os.path.exists(path):
            print("making", os.path.relpath(path, MEDIA))
            make(path, label, seconds)
        total += os.path.getsize(path)
    total += make_music(force)
    make_photos(force)
    make_books(force)
    make_livetv(force)
    make_podcast(force)
    print(f"done: {len(ITEMS)} videos + music, {total / 1e6:.1f} MB in {MEDIA}")


if __name__ == "__main__":
    main()
