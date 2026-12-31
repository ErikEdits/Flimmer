"""Test tool: saves into its "own" download folder (first argument) instead of the folder it runs in,
like programs that always use ~/Downloads. Modes: (none) = finished files + an unfinished .part,
--warten = one file, then waits (to be stopped), --fehler = one file, then exit code 3."""
import os
import sys
import time

folder = sys.argv[1]
mode = sys.argv[2] if len(sys.argv) > 2 else ""


def write(rel, size=2048):
    path = os.path.join(folder, rel)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as f:
        f.write(os.urandom(size))
    print("gespeichert: " + rel)


if mode == "--warten":
    write("langsam.mp4")
    print("wartet ...", flush=True)
    for _ in range(240):  # keeps downloading: the file changes every half second
        time.sleep(0.5)
        with open(os.path.join(folder, "langsam.mp4"), "ab") as f:
            f.write(os.urandom(512))
elif mode == "--fehler":
    write("kaputt.mp4")
    sys.exit(3)
else:
    write(os.path.join("Serie", "Folge 1.mkv"))
    write("film.mp4")
    write("halb.mp4.part")
