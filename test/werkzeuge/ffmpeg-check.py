"""Test tool: shows which ffmpeg a started program gets (Jellyfin's or one installed on the system)."""
import os
import shutil
import subprocess

print("FLIMMER_FFMPEG=" + os.environ.get("FLIMMER_FFMPEG", ""))
print("FLIMMER_FFPROBE=" + os.environ.get("FLIMMER_FFPROBE", ""))
print("PATH_LAST=" + os.environ.get("PATH", "").split(os.pathsep)[-1])
found = shutil.which("ffmpeg") or ""
print("WHICH=" + found)
if found:
    out = subprocess.run(["ffmpeg", "-hide_banner", "-version"], capture_output=True, text=True).stdout
    print("RUNS=" + (out.splitlines()[0] if out else "no output"))
