"""Generates small dummy test media for the Flimmer test server (needs ffmpeg on PATH).

Every video has two audio tracks (jpn + ger), two subtitle tracks (ASS ger + SRT eng) and chapters,
so the client can test track switching, subtitle styles and chapter skipping.
Folder names carry real TMDb ids so trailers, calendar and posters have data to return.

Usage:  python -I test/make_media.py          (skips files that already exist)
        python -I test/make_media.py --music  (only the music library)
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


def main():
    force = "--force" in sys.argv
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
    print(f"done: {len(ITEMS)} videos + music, {total / 1e6:.1f} MB in {MEDIA}")


if __name__ == "__main__":
    main()
