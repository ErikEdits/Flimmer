"""Test for the Flimmer Werkzeuge plugin on the TEST server (port 8198, started with jf_test.py start).

  python -I -X utf8 test/tools_test.py

Copies the test tools from test/werkzeuge into the test server's tools folder, sets a target folder
(test/jf-data/werkzeuge-ziel), then starts every tool through the API: arguments, typed answers,
arrow keys, files in the target folder, access rules, and the pass-through of a tool's own web interface
(HTML/CSS rewriting, redirect, cookie path, WebSocket).
"""
import base64
import json
import re
import os
import shutil
import socket
import sys
import time
import urllib.error
import urllib.request

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import jf_test as jf  # noqa: E402

PLUGIN_ID = "566f323a-8487-478a-87fa-44afea21cdef"
HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS_SRC = os.path.join(HERE, "werkzeuge")
TOOLS_DIR = os.path.join(jf.DATA, "data", "data", "flimmer-werkzeuge")  # Jellyfin DataPath = <datadir>/data
TARGET = os.path.join(jf.DATA, "werkzeuge-ziel")
CATCH = os.path.join(jf.DATA, "werkzeuge-auffang")

results = []


def check(name, ok, detail=""):
    results.append((name, bool(ok)))
    print(("OK   " if ok else "FAIL ") + name + (" - " + str(detail) if detail else ""), flush=True)


def status_of(method, path, token=None, body=None):
    try:
        jf.req(method, path, body, token=token, raw=True)
        return 200
    except urllib.error.HTTPError as e:
        return e.code


def output(token, run_id, frm=0):
    r = jf.req("GET", f"/FlimmerTools/Runs/{run_id}/Output", token=token, params={"from": frm})
    return r


def read_all(token, run_id):
    text, frm = b"", 0
    while True:
        r = output(token, run_id, frm)
        text += base64.b64decode(r["data"])
        frm = r["to"]
        if frm >= r["end"]:
            return text.decode("utf-8", "replace"), r["run"]


def wait_for(token, run_id, needle, timeout=30):
    end = time.time() + timeout
    while time.time() < end:
        text, run = read_all(token, run_id)
        if needle in text:
            return text, run
        if run["state"] != "running":
            return text, run
        time.sleep(0.3)
    return read_all(token, run_id)


def wait_end(token, run_id, timeout=30):
    end = time.time() + timeout
    while time.time() < end:
        text, run = read_all(token, run_id)
        if run["state"] != "running":
            return text, run
        time.sleep(0.3)
    return read_all(token, run_id)


def start(token, tool, inp="", target=0):
    return jf.req("POST", "/FlimmerTools/Runs", {"Tool": tool, "Input": inp, "Target": target, "Cols": 100, "Rows": 30}, token=token)


def send(token, run_id, data):
    jf.req("POST", f"/FlimmerTools/Runs/{run_id}/Input", {"Data": data}, token=token)


def http_get(url):
    req = urllib.request.Request(url)
    opener = urllib.request.build_opener(NoRedirect)
    try:
        with opener.open(req, timeout=20) as r:
            return r.status, dict(r.headers), r.read().decode("utf-8", "replace")
    except urllib.error.HTTPError as e:
        return e.code, dict(e.headers), e.read().decode("utf-8", "replace")


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *a, **k):
        return None


def ws_echo(path, message):
    s = socket.create_connection(("127.0.0.1", jf.PORT), timeout=10)
    key = base64.b64encode(os.urandom(16)).decode()
    s.sendall((f"GET {path} HTTP/1.1\r\nHost: 127.0.0.1:{jf.PORT}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
               f"Sec-WebSocket-Key: {key}\r\nSec-WebSocket-Version: 13\r\n\r\n").encode())
    head = b""
    while b"\r\n\r\n" not in head:
        chunk = s.recv(1)
        if not chunk:
            break
        head += chunk
    if b" 101 " not in head.split(b"\r\n")[0]:
        s.close()
        return "no upgrade: " + head.split(b"\r\n")[0].decode()
    payload = message.encode()
    mask = os.urandom(4)
    s.sendall(bytes([0x81, 0x80 | len(payload)]) + mask + bytes(b ^ mask[i % 4] for i, b in enumerate(payload)))
    h = s.recv(2)
    ln = h[1] & 0x7F
    data = b""
    while len(data) < ln:
        data += s.recv(ln - len(data))
    s.close()
    return data.decode()


def main():
    jf.wait_up()
    admin, _ = jf.login("admin")
    user, _ = jf.login("user")

    # fresh tools folder and target folder
    shutil.rmtree(TOOLS_DIR, ignore_errors=True)
    shutil.rmtree(TARGET, ignore_errors=True)
    shutil.rmtree(CATCH, ignore_errors=True)
    os.makedirs(CATCH)
    open(os.path.join(CATCH, "alt.txt"), "w").write("war schon vorher da")
    os.makedirs(TOOLS_DIR)
    for f in os.listdir(TOOLS_SRC):
        shutil.copy2(os.path.join(TOOLS_SRC, f), TOOLS_DIR)
    shutil.copy2(os.path.join(TOOLS_SRC, "frage.py"), os.path.join(TOOLS_DIR, ".versteckt.py"))

    cfg = jf.req("GET", f"/Plugins/{PLUGIN_ID}/Configuration", token=admin)
    cfg["ToolsFolder"] = ""
    cfg["Targets"] = [{"Name": "Test-Ziel", "Path": TARGET}]
    cfg["ScanLibraryAfterRun"] = True
    cfg["UseCatchFolder"] = True
    cfg["CatchFolder"] = CATCH  # never the default: on this PC that would be a real Downloads folder
    jf.req("POST", f"/Plugins/{PLUGIN_ID}/Configuration", cfg, token=admin)

    # access rules
    check("no login: 401", status_of("GET", "/FlimmerTools/Tools") == 401)
    check("normal user: 403", status_of("GET", "/FlimmerTools/Tools", token=user) == 403)
    check("normal user cannot start", status_of("POST", "/FlimmerTools/Runs", token=user, body={"Tool": "hallo.bat", "Target": 0}) == 403)
    st, _, body = http_get(jf.BASE + "/FlimmerTools/Assets/xterm.js")
    check("console script served", st == 200 and "Terminal" in body, f"{st}, {len(body)} chars")
    check("only known assets", http_get(jf.BASE + "/FlimmerTools/Assets/..%2Fmeta.json")[0] == 404)

    tools = jf.req("GET", "/FlimmerTools/Tools", token=admin)
    by = {t["id"]: t for t in tools["tools"]}
    check("tools folder is the default", tools["folder"].lower() == TOOLS_DIR.lower(), tools["folder"])
    check("tools found", {"hallo.bat", "frage.py", "menue.ps1", "webui.py", "ffmpeg-check.py", "speichern.py"} <= set(by), sorted(by))
    check("notes and hidden files ignored", "notiz.txt" not in by and ".versteckt.py" not in by)
    check("kinds", by["hallo.bat"]["kind"] == "Batch-Datei" and by["frage.py"]["kind"] == "Python-Skript" and by["menue.ps1"]["kind"] == "PowerShell-Skript",
          [(k, v["kind"]) for k, v in by.items()])
    check("Linux program marked", "linux-programm" in by and by["linux-programm"]["problem"], by.get("linux-programm"))
    check("target listed", tools["targets"] and tools["targets"][0]["path"] == TARGET)
    check("unknown tool refused", status_of("POST", "/FlimmerTools/Runs", token=admin, body={"Tool": "../../jellyfin.exe", "Target": 0}) == 400)
    check("bad target refused", status_of("POST", "/FlimmerTools/Runs", token=admin, body={"Tool": "hallo.bat", "Target": 5}) == 400)

    # 1) batch file with arguments, runs in the target folder
    run = start(admin, "hallo.bat", 'eins "zwei drei" {ziel}')
    check("batch: started in a console", run["state"] == "running" and run["mode"] == "ConPTY", run["mode"])
    text, run = wait_end(admin, run["id"])
    check("batch: arguments arrive", 'eins "zwei drei"' in text and TARGET in text, text.strip()[-200:])
    check("batch: ends with code 0", run["state"] == "done" and run["exitCode"] == 0, run)
    check("batch: file lands in the target folder", os.path.exists(os.path.join(TARGET, "bat-datei.txt")))

    # 2) python: answer a question, progress bar
    run = start(admin, "frage.py", "--test")
    text, _ = wait_for(admin, run["id"], "Wie heisst")
    check("python: asks", "Wie heisst die Datei?" in text and "['--test']" in text, text[-300:])
    check("python: FLIMMER_ZIEL set", "FLIMMER_ZIEL: " + TARGET in text)
    send(admin, run["id"], "testdatei\r")
    text, run = wait_end(admin, run["id"])
    check("python: answer used, file saved", os.path.exists(os.path.join(TARGET, "testdatei.txt")) and "gespeichert: testdatei.txt" in text, text[-200:])
    check("python: progress bar with \\r", "100 %" in text)

    # 3) powershell menu with arrow keys
    run = start(admin, "menue.ps1")
    text, _ = wait_for(admin, run["id"], "Dritter", timeout=40)
    check("menu: shown", "Erster" in text and "Dritter" in text, text[-200:])
    jf.req("POST", f"/FlimmerTools/Runs/{run['id']}/Resize", {"Cols": 90, "Rows": 25}, token=admin)
    send(admin, run["id"], "\x1b[B")
    time.sleep(0.5)
    send(admin, run["id"], "\r")
    text, run = wait_end(admin, run["id"], timeout=40)
    menu_file = os.path.join(TARGET, "menue.txt")
    chosen = open(menu_file, encoding="utf-8-sig").read().strip() if os.path.exists(menu_file) else "(no file)"
    check("menu: arrow key + Enter choose the second entry", chosen == "Gewaehlt: Zweiter", chosen)

    # 4) web interface of a tool
    run = start(admin, "webui.py")
    text, _ = wait_for(admin, run["id"], "Port")
    plain = re.sub(r"\x1b\][^\x07]*\x07|\x1b\[[0-9;?]*[A-Za-z]", "", text)
    port = int(re.search(r"Port (\d+)", plain).group(1))
    ports = []
    for _ in range(20):
        ports = jf.req("GET", f"/FlimmerTools/Runs/{run['id']}/Ports", token=admin)["ports"]
        if ports:
            break
        time.sleep(0.5)
    check("web: port found automatically", port in ports, f"{port} in {ports}")
    web = jf.req("POST", f"/FlimmerTools/Runs/{run['id']}/Web", {"Port": port}, token=admin)
    prefix = "/" + web["url"].rstrip("/")
    base = jf.BASE + prefix
    st, hd, html = http_get(base)
    check("web: address without slash redirects", st in (301, 302) and hd.get("Location", "").endswith(prefix + "/"), (st, hd.get("Location")))
    st, hd, html = http_get(base + "/")
    check("web: page through Jellyfin without login", st == 200 and "Werkzeug-Weboberflaeche" in html, st)
    check("web: links rewritten", f'href="{prefix}/style.css"' in html and f'src="{prefix}/pic.svg"' in html and f'href="{prefix}/redirect"' in html)
    check("web: helper script injected", 'var P="' + prefix + '"' in html)
    check("web: frame block removed", "X-Frame-Options" not in hd and "x-frame-options" not in {k.lower() for k in hd})
    check("web: cookie path under the prefix", f"Path={prefix}/" in hd.get("Set-Cookie", ""), hd.get("Set-Cookie"))
    st, hd, css = http_get(base + "/style.css")
    check("web: CSS url() rewritten", f"url({prefix}/pic.svg)" in css, css)
    st, hd, api = http_get(base + "/api/hallo?x=1")
    check("web: API call", st == 200 and api == "Hallo vom Werkzeug", (st, api))
    st, hd, _ = http_get(base + "/redirect")
    check("web: redirect stays under the prefix", st == 302 and hd.get("Location") == prefix + "/api/hallo", hd.get("Location"))
    check("web: WebSocket", ws_echo(prefix + "/ws", "ping") == "echo: ping")
    wrong = prefix.rsplit("/", 1)[0] + "/" + "0" * 32
    check("web: wrong secret refused", http_get(jf.BASE + wrong + "/")[0] == 404)

    jf.req("POST", f"/FlimmerTools/Runs/{run['id']}/Stop", token=admin)
    text, run = wait_end(admin, run["id"], timeout=20)
    check("stop: run stopped", run["state"] == "stopped", run["state"])
    check("stop: web interface gone", http_get(base + "/")[0] == 404)

    # 5) Jellyfin's own ffmpeg is handed to the programs
    info = jf.req("GET", "/FlimmerTools/Tools", token=admin)
    jf_ffmpeg = os.path.join(jf.JF_DIR, "ffmpeg.exe")
    run = start(admin, "ffmpeg-check.py")
    text, run = wait_end(admin, run["id"])
    plain = re.sub(r"\x1b\][^\x07]*\x07|\x1b\[[0-9;?]*[A-Za-z]", "", text)
    got = dict(line.split("=", 1) for line in plain.splitlines() if "=" in line and line.split("=", 1)[0].isupper())
    check("ffmpeg: FLIMMER_FFMPEG is Jellyfin's", got.get("FLIMMER_FFMPEG", "").lower() == jf_ffmpeg.lower(), got.get("FLIMMER_FFMPEG"))
    check("ffmpeg: FLIMMER_FFPROBE set", got.get("FLIMMER_FFPROBE", "").lower().endswith("ffprobe.exe"), got.get("FLIMMER_FFPROBE"))
    if info.get("ffmpegSource") == "jellyfin":
        check("ffmpeg: page shows Jellyfin's", (info.get("ffmpeg") or "").lower() == jf_ffmpeg.lower(), info.get("ffmpeg"))
        check("ffmpeg: plain 'ffmpeg' finds Jellyfin's", got.get("WHICH", "").lower() == jf_ffmpeg.lower(), got.get("WHICH"))
    else:
        check("ffmpeg: page shows the system's", info.get("ffmpegSource") == "system" and info.get("ffmpeg"), info.get("ffmpeg"))
        check("ffmpeg: system ffmpeg keeps priority", got.get("WHICH", "").lower() == (info.get("ffmpeg") or "").lower(), got.get("WHICH"))
        check("ffmpeg: Jellyfin's folder at the end of PATH", got.get("PATH_LAST", "").rstrip("\\").lower() == jf.JF_DIR.rstrip("\\").lower(), got.get("PATH_LAST"))
    check("ffmpeg: it runs", got.get("RUNS", "").startswith("ffmpeg version"), got.get("RUNS"))
    print("     (ffmpeg source on this server:", info.get("ffmpegSource"), ")")

    # 6) catch folder: files a program saves into its own folder are moved into the target folder
    info = jf.req("GET", "/FlimmerTools/Tools", token=admin)
    check("catch: folder in use", (info.get("catchFolder") or "").lower() == CATCH.lower(), info.get("catchFolder"))
    check("catch: no default on Windows", info.get("defaultCatchFolder") is None, info.get("defaultCatchFolder"))
    run = start(admin, "speichern.py", f'"{CATCH}"')
    text, run = wait_end(admin, run["id"])
    plain = re.sub(r"\x1b\][^\x07]*\x07|\x1b\[[0-9;?]*[A-Za-z]", "", text)
    check("catch: files moved", os.path.isfile(os.path.join(TARGET, "Serie", "Folge 1.mkv")) and os.path.isfile(os.path.join(TARGET, "film.mp4")))
    check("catch: console tells it", "[2 Dateien in den Zielordner verschoben]" in plain and "[1 Datei im Auffangordner gelassen" in plain, plain[-300:])
    check("catch: run ends normally after moving", run["state"] == "done", run["state"])
    check("catch: unfinished .part stays", os.path.isfile(os.path.join(CATCH, "halb.mp4.part")))
    check("catch: older files stay", os.path.isfile(os.path.join(CATCH, "alt.txt")))
    check("catch: emptied subfolder removed", not os.path.exists(os.path.join(CATCH, "Serie")))
    run = start(admin, "speichern.py", f'"{CATCH}"')
    wait_end(admin, run["id"])
    check("catch: same name gets (2)", os.path.isfile(os.path.join(TARGET, "film (2).mp4")) and os.path.isfile(os.path.join(TARGET, "Serie", "Folge 1 (2).mkv")))
    run = start(admin, "speichern.py", f'"{CATCH}" --fehler')
    text, run = wait_end(admin, run["id"])
    check("catch: failed run still moves", run["state"] == "failed" and os.path.isfile(os.path.join(TARGET, "kaputt.mp4")), run["state"])
    run = start(admin, "speichern.py", f'"{CATCH}" --warten')
    wait_for(admin, run["id"], "wartet")
    jf.req("POST", f"/FlimmerTools/Runs/{run['id']}/Stop", token=admin)
    text, run = wait_end(admin, run["id"])
    check("catch: stopped run moves nothing", run["state"] == "stopped" and os.path.isfile(os.path.join(CATCH, "langsam.mp4")) and not os.path.exists(os.path.join(TARGET, "langsam.mp4")))
    os.remove(os.path.join(CATCH, "langsam.mp4"))
    slow = start(admin, "speichern.py", f'"{CATCH}" --warten')
    wait_for(admin, slow["id"], "wartet")
    run = start(admin, "speichern.py", f'"{CATCH}" --fehler')
    text, run = wait_end(admin, run["id"])
    plain = re.sub(r"\x1b\][^\x07]*\x07|\x1b\[[0-9;?]*[A-Za-z]", "", text)
    check("catch: other program still writing: its file stays", os.path.isfile(os.path.join(CATCH, "langsam.mp4")), plain[-200:])
    check("catch: the ended program's own file is moved anyway", os.path.isfile(os.path.join(TARGET, "kaputt (2).mp4")) and "[1 Datei in den Zielordner verschoben]" in plain, plain[-250:])
    jf.req("POST", f"/FlimmerTools/Runs/{slow['id']}/Stop", token=admin)
    wait_end(admin, slow["id"])
    cfg = jf.req("GET", f"/Plugins/{PLUGIN_ID}/Configuration", token=admin)
    cfg["UseCatchFolder"] = False
    jf.req("POST", f"/Plugins/{PLUGIN_ID}/Configuration", cfg, token=admin)
    before = set(os.listdir(TARGET))
    run = start(admin, "speichern.py", f'"{CATCH}"')
    wait_end(admin, run["id"])
    check("catch: switched off moves nothing", set(os.listdir(TARGET)) == before and os.path.isfile(os.path.join(CATCH, "film.mp4")))
    cfg["UseCatchFolder"] = True
    jf.req("POST", f"/Plugins/{PLUGIN_ID}/Configuration", cfg, token=admin)

    runs = jf.req("GET", "/FlimmerTools/Runs", token=admin)
    check("runs listed", len(runs) >= 4)
    check("finished run can be removed", status_of("DELETE", f"/FlimmerTools/Runs/{runs[-1]['id']}", token=admin) == 200)

    failed = [n for n, ok in results if not ok]
    print("RESULT:", "ALL OK" if not failed else f"{len(failed)} FAILED: " + ", ".join(failed), f"({len(results)} checks)")


if __name__ == "__main__":
    main()
