"""Discord status for playback in another Jellyfin app (e.g. Jellyfin in the browser).

A fake "browser" session of the test user plays a movie on the test server (port 8198) while Flimmer runs
started in the background (--background, hidden in the tray). Flimmer has to notice the playback, its pause,
a jump and the stop. Test profiles never send to the real Discord: Flimmer only writes the status to its log.

Needs the test server running (python -I test/jf_test.py start). Passwords are never printed.
"""
import ctypes
import ctypes.wintypes as wt
import json
import os
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "test"))
import jf_test as jf  # noqa: E402

# FLIMMER_TEST_EXE: test another build, e.g. dist\publish\Flimmer.exe before a release
EXE = Path(os.environ.get("FLIMMER_TEST_EXE") or ROOT / "client" / "Flimmer" / "bin" / "Debug" / "net10.0-windows10.0.19041.0" / "Flimmer.exe")
HOME = ROOT / "test" / "client-home"
WEB = 'MediaBrowser Client="Jellyfin Web", Device="Firefox", DeviceId="fake-browser-presence", Version="10.10.0"'
fails = 0


def check(name, ok, info=""):
    global fails
    print(("OK   " if ok else "FAIL ") + name + ("" if ok else f"  -> {info}"))
    if not ok:
        fails += 1


def web(method, path, body=None, token=None):
    r = urllib.request.Request(jf.BASE + path, data=json.dumps(body).encode() if body is not None else None, method=method)
    r.add_header("Content-Type", "application/json")
    r.add_header("Authorization", WEB + (f', Token="{token}"' if token else ""))
    with urllib.request.urlopen(r, timeout=60) as resp:
        c = resp.read()
        return json.loads(c) if c else None


def visible_windows(pid):
    user32 = ctypes.windll.user32
    found = []

    @ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)
    def cb(hwnd, _):
        p = wt.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(p))
        if p.value == pid and user32.IsWindowVisible(hwnd):
            buf = ctypes.create_unicode_buffer(200)
            user32.GetWindowTextW(hwnd, buf, 200)
            found.append(buf.value)
        return True

    user32.EnumWindows(cb, 0)
    return found


def log_text(since):
    out = []
    for f in sorted((HOME / "logs").glob("*.log")):
        if f.stat().st_mtime >= since - 5:
            out.append(f.read_text(encoding="utf-8", errors="replace"))
    return "\n".join(out)


def main():
    jf.wait_up()
    c = jf.creds()["user"]
    auth = web("POST", "/Users/AuthenticateByName", {"Username": c["name"], "Pw": c["password"]})
    tok, uid = auth["AccessToken"], auth["User"]["Id"]
    items = web("GET", f"/Users/{uid}/Items?Recursive=true&IncludeItemTypes=Movie&searchTerm=Your%20Name", token=tok)["Items"]
    movie = items[0]
    mid, name = movie["Id"], movie["Name"]
    run = movie.get("RunTimeTicks") or 0
    print("browser plays:", name, f"({run / 1e7:.0f} s)")

    env = dict(os.environ, FLIMMER_HOME=str(HOME), FLIMMER_OFFSCREEN="1", FLIMMER_SILENT="1")
    script = HOME / "presence-script.txt"
    script.write_text("wait:95\nexit\n", encoding="utf-8")
    env["FLIMMER_SCRIPT"] = str(script)
    started = time.time()
    proc = subprocess.Popen([str(EXE), "--background"], env=env)
    try:
        time.sleep(12)
        wins = visible_windows(proc.pid)
        check("started in the background: no visible window", not wins, wins)

        def report(kind, pos_s, paused=False):
            body = {"ItemId": mid, "PositionTicks": int(pos_s * 1e7), "IsPaused": paused, "PlayMethod": "DirectPlay",
                    "PlaySessionId": "fake-presence", "CanSeek": True}
            web("POST", "/Sessions/Playing" + kind, body, token=tok)

        report("", 600)
        time.sleep(14)
        report("/Progress", 614)
        time.sleep(4)
        report("/Progress", 618, paused=True)
        time.sleep(14)
        report("/Progress", 1200)  # jump while playing again
        time.sleep(14)
        report("/Stopped", 1214)
        time.sleep(20)
    finally:
        try:
            proc.wait(timeout=60)
        except subprocess.TimeoutExpired:
            proc.kill()
        try:
            web("POST", "/Sessions/Logout", token=tok)
        except Exception:
            pass
        script.unlink(missing_ok=True)

    log = log_text(started)
    lines = [l for l in log.splitlines() if "other device presence" in l or "discord (test" in l or "autostart" in l or "background" in l]
    print("--- log ---")
    print("\n".join(l[-200:] for l in lines))
    print("-----------")
    check("background start logged", "start in the background (tray)" in log)
    check("autostart not written by a test profile", "autostart (test, not written): on" in log)
    check("browser playback noticed", f"Jellyfin Web on Firefox: {name} at 6" in log, "no line")
    check("Discord status 'Watching' with the title", f"type=3 details={name}" in log)
    check("pause noticed", "(paused)" in log and "state=Pausiert" in log)
    check("jump to 1200 s noticed", "at 1200s" in log or "at 1201s" in log or "at 1202s" in log)
    check("stop clears the status", "other device presence: nothing playing" in log and "discord (test, not sent): clear" in log)
    check("nothing sent to the real Discord", "Discord RPC:" not in log)
    print("RESULT:", "ALL OK" if fails == 0 else f"{fails} FAIL")
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
