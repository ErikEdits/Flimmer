"""Test harness: runs a SEPARATE Jellyfin (own data in test/jf-data, port 8198) with the Flimmer
Companion plugin and the dummy media from test/media. The real Jellyfin server is never touched.

Usage (from the flimmer folder):
  python -I test/jf_test.py setup    # fresh jf-data, network.xml (port 8198), copy plugin
  python -I test/jf_test.py start    # start the test server in the background
  python -I test/jf_test.py init     # (server running) wizard, admin + test user, libraries, scan
  python -I test/jf_test.py show     # print the libraries as the API sees them
  python -I test/jf_test.py status   # is the test server running?
  python -I test/jf_test.py stop     # stop ONLY the test server started from here
  python -I test/jf_test.py copy     # copy a freshly built plugin DLL (then restart)
  python -I test/jf_test.py restart  # stop + start
  python -I test/jf_test.py rescan   # rescan all libraries
  python -I test/jf_test.py all      # setup + start + init (fresh test server from scratch)
"""
import json
import os
import secrets
import shutil
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
DATA = os.path.join(HERE, "jf-data")
MEDIA = os.path.join(HERE, "media")
PORT = 8198
BASE = f"http://127.0.0.1:{PORT}"
CREDS = os.path.join(HERE, "test-user.json")  # local test-only accounts
PID_FILE = os.path.join(DATA, "server.pid")
JF_DIR = r"C:\Program Files\Jellyfin\Server"
JF_EXE = os.path.join(JF_DIR, "jellyfin.exe")
PLUGIN_DIR = os.path.join(ROOT, "server-plugin")
PLUGIN_DLL = os.path.join(PLUGIN_DIR, "Jellyfin.Plugin.Flimmer", "bin", "Release", "net10.0", "Jellyfin.Plugin.Flimmer.dll")
TOOLS_DLL = os.path.join(PLUGIN_DIR, "Jellyfin.Plugin.FlimmerTools", "bin", "Release", "net10.0", "Jellyfin.Plugin.FlimmerTools.dll")
AUTH_HEADER = 'MediaBrowser Client="FlimmerTest", Device="test", DeviceId="flimmer-test-harness", Version="1.0"'

NETWORK_XML = f"""<?xml version="1.0" encoding="utf-8"?>
<NetworkConfiguration xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
  <EnableHttps>false</EnableHttps>
  <InternalHttpPort>{PORT}</InternalHttpPort>
  <InternalHttpsPort>8922</InternalHttpsPort>
  <PublicHttpPort>{PORT}</PublicHttpPort>
  <PublicHttpsPort>8922</PublicHttpsPort>
  <AutoDiscovery>false</AutoDiscovery>
  <EnableUPnP>false</EnableUPnP>
  <EnableIPv4>true</EnableIPv4>
  <EnableIPv6>false</EnableIPv6>
  <EnableRemoteAccess>true</EnableRemoteAccess>
</NetworkConfiguration>
"""


def dirs():
    return {k: os.path.join(DATA, k) for k in ("data", "config", "cache", "log")}


def copy_plugin():
    if not os.path.exists(PLUGIN_DLL):
        raise SystemExit("plugin not built - run server-plugin\\build.ps1 first")
    plugdir = os.path.join(dirs()["data"], "plugins", "Flimmer Companion_1.0.0.0")
    os.makedirs(plugdir, exist_ok=True)
    shutil.copy2(PLUGIN_DLL, plugdir)
    shutil.copy2(os.path.join(PLUGIN_DIR, "meta.json"), plugdir)
    shutil.copy2(os.path.join(PLUGIN_DIR, "thumb.png"), plugdir)
    print("plugin copied to", plugdir)
    if os.path.exists(TOOLS_DLL):  # Flimmer Werkzeuge (second plugin)
        tooldir = os.path.join(dirs()["data"], "plugins", "Flimmer Werkzeuge_1.0.0.0")
        os.makedirs(tooldir, exist_ok=True)
        shutil.copy2(TOOLS_DLL, tooldir)
        shutil.copy2(os.path.join(PLUGIN_DIR, "werkzeuge", "meta.json"), tooldir)
        shutil.copy2(os.path.join(PLUGIN_DIR, "werkzeuge", "thumb.png"), tooldir)
        print("plugin copied to", tooldir)


def setup():
    if is_running():
        raise SystemExit("test server is running - stop it first")
    if os.path.isdir(DATA):
        shutil.rmtree(DATA)
    for d in dirs().values():
        os.makedirs(d)
    with open(os.path.join(dirs()["config"], "network.xml"), "w", encoding="utf-8") as f:
        f.write(NETWORK_XML)
    copy_plugin()
    print("data dir ready:", DATA)


# ---------------------------------------------------------------- process control

def _pid():
    try:
        with open(PID_FILE, encoding="utf-8") as f:
            return int(f.read().strip())
    except (OSError, ValueError):
        return None


def _cmdline(pid):
    """Command line of a process (empty if it does not exist)."""
    ps = ("$p = Get-CimInstance Win32_Process -Filter \"ProcessId=%d\"; if ($p) { $p.CommandLine }" % pid)
    r = subprocess.run(["powershell", "-NoProfile", "-Command", ps], capture_output=True, text=True)
    return r.stdout.strip()


def is_running():
    pid = _pid()
    return bool(pid) and DATA.lower() in _cmdline(pid).lower()


def start():
    if is_running():
        print("test server already running, PID", _pid(), "->", BASE)
        return
    if not os.path.isdir(dirs()["config"]):
        raise SystemExit("run 'setup' first")
    d = dirs()
    args = [JF_EXE, "--datadir", d["data"], "--configdir", d["config"], "--cachedir", d["cache"],
            "--logdir", d["log"], "--webdir", os.path.join(JF_DIR, "jellyfin-web"),
            "--ffmpeg", os.path.join(JF_DIR, "ffmpeg.exe"), "--nonetchange"]
    log = open(os.path.join(d["log"], "console.log"), "ab")
    flags = 0x00000008 | 0x00000200 | 0x08000000  # DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP | CREATE_NO_WINDOW
    p = subprocess.Popen(args, cwd=JF_DIR, stdout=log, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL, creationflags=flags)
    with open(PID_FILE, "w", encoding="utf-8") as f:
        f.write(str(p.pid))
    print("test server starting, PID", p.pid, "->", BASE)
    wait_up()
    print("test server is up:", BASE)


def stop():
    pid = _pid()
    if not pid:
        print("no PID file - test server not started from here")
        return
    cmd = _cmdline(pid)
    if not cmd:
        print("test server not running")
    elif DATA.lower() not in cmd.lower():
        print(f"PID {pid} is not the test server - not touching it")
        return
    else:
        subprocess.run(["taskkill", "/PID", str(pid), "/F"], capture_output=True)
        for _ in range(30):
            if not _cmdline(pid):
                break
            time.sleep(0.5)
        print("stopped test server PID", pid)
    try:
        os.remove(PID_FILE)
    except OSError:
        pass


def status():
    print(("running, PID %s -> %s" % (_pid(), BASE)) if is_running() else "not running")


def restart():
    stop()
    start()


# ---------------------------------------------------------------- API helpers

def req(method, path, body=None, token=None, params=None, raw=False):
    url = BASE + path
    if params:
        url += "?" + urllib.parse.urlencode(params, doseq=True)
    data = json.dumps(body).encode() if body is not None else None
    r = urllib.request.Request(url, data=data, method=method)
    r.add_header("Content-Type", "application/json")
    r.add_header("Authorization", AUTH_HEADER + (f', Token="{token}"' if token else ""))
    for attempt in range(60):
        try:
            with urllib.request.urlopen(r, timeout=120) as resp:
                content = resp.read()
                if raw:
                    return resp.status, content
                return json.loads(content) if content else None
        except urllib.error.HTTPError as e:
            if e.code != 503 or attempt == 59:
                raise
            time.sleep(2)  # server still starting


def creds():
    with open(CREDS, encoding="utf-8") as f:
        return json.load(f)


def login(who="user"):
    c = creds()[who]
    res = req("POST", "/Users/AuthenticateByName", {"Username": c["name"], "Pw": c["password"]})
    return res["AccessToken"], res["User"]["Id"]


def wait_up(timeout=180):
    end = time.time() + timeout
    while time.time() < end:
        try:
            req("GET", "/System/Info/Public")
            return
        except Exception:
            time.sleep(1)
    raise SystemExit("server not reachable - see " + os.path.join(dirs()["log"], "console.log"))


def wait_scan(token):
    time.sleep(10)
    for _ in range(300):
        tasks = req("GET", "/ScheduledTasks", token=token)
        if not [t for t in tasks if t.get("State") == "Running"]:
            return
        time.sleep(2)


def init():
    wait_up()
    if not os.path.exists(CREDS):
        with open(CREDS, "w", encoding="utf-8") as f:
            json.dump({
                "note": "Local test-only accounts for the Flimmer test server (port 8198). Not used anywhere else.",
                "server": BASE,
                "admin": {"name": "admin", "password": secrets.token_urlsafe(12)},
                "user": {"name": "tester", "password": secrets.token_urlsafe(12)},
            }, f, indent=2)
    c = creds()
    req("POST", "/Startup/Configuration", {"UICulture": "de", "MetadataCountryCode": "DE", "PreferredMetadataLanguage": "de"})
    req("GET", "/Startup/User")
    req("POST", "/Startup/User", {"Name": c["admin"]["name"], "Password": c["admin"]["password"]})
    req("POST", "/Startup/RemoteAccess", {"EnableRemoteAccess": True, "EnableAutomaticPortMapping": False})
    req("POST", "/Startup/Complete")
    token, _ = login("admin")
    users = req("GET", "/Users", token=token)
    if not any(u["Name"] == c["user"]["name"] for u in users):
        req("POST", "/Users/New", {"Name": c["user"]["name"], "Password": c["user"]["password"]}, token)
    for name, ctype, sub in LIBRARIES:
        req("POST", "/Library/VirtualFolders",
            {"LibraryOptions": {"EnableRealtimeMonitor": False, "PreferredMetadataLanguage": "de", "MetadataCountryCode": "DE"}},
            token, {"name": name, "collectionType": ctype, "paths": os.path.join(MEDIA, sub), "refreshLibrary": "false"})
    # One scan after both libraries exist (a scan started per library can skip the second one).
    req("POST", "/Library/Refresh", token=token)
    wait_scan(token)
    print("users admin + tester created, libraries Filme + Serien scanned")
    print("credentials:", CREDS)


LIBRARIES = (("Filme", "movies", "Filme"), ("Serien", "tvshows", "Serien"), ("Musik", "music", "Musik"),
             ("Fotos", "homevideos", "Fotos"), ("Bücher", "books", "Buecher"))
STREAM_PORT = 8199
STREAM_PID = os.path.join(os.path.dirname(os.path.abspath(__file__)), "jf-data", "streams.pid")


def streams_start():
    """Serves test/media/LiveTV on 127.0.0.1:8199 (the M3U tuner of the test server points there)."""
    try:
        with open(STREAM_PID, encoding="utf-8") as f:
            pid = int(f.read())
        if "http.server" in _cmdline(pid):
            print("stream server already running, PID", pid)
            return
    except (OSError, ValueError):
        pass
    flags = 0x00000008 | 0x00000200 | 0x08000000
    p = subprocess.Popen([sys.executable, "-I", "-m", "http.server", str(STREAM_PORT), "--bind", "127.0.0.1", "-d", os.path.join(MEDIA, "LiveTV")],
                         stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, stdin=subprocess.DEVNULL, creationflags=flags)
    with open(STREAM_PID, "w", encoding="utf-8") as f:
        f.write(str(p.pid))
    print("stream server on port", STREAM_PORT, "PID", p.pid)


def streams_stop():
    try:
        with open(STREAM_PID, encoding="utf-8") as f:
            pid = int(f.read())
    except (OSError, ValueError):
        print("stream server not started from here")
        return
    if "http.server" in _cmdline(pid):
        subprocess.run(["taskkill", "/PID", str(pid), "/F"], capture_output=True)
        print("stopped stream server PID", pid)
    os.remove(STREAM_PID)


def livetv():
    """Adds the M3U tuner + XMLTV guide (test/media/LiveTV) to the test server and refreshes the guide."""
    wait_up()
    streams_start()
    token, _ = login("admin")
    d = os.path.join(MEDIA, "LiveTV")
    hosts = req("GET", "/System/Configuration/livetv", token=token).get("TunerHosts", [])
    if not any(h.get("Type") == "m3u" for h in hosts):
        req("POST", "/LiveTv/TunerHosts", {"Type": "m3u", "Url": os.path.join(d, "channels.m3u"), "FriendlyName": "Flimmer Test", "TunerCount": 3,
                                            "ImportFavoritesOnly": False, "AllowHWTranscoding": False, "EnableStreamLooping": True}, token)
        req("POST", "/LiveTv/ListingProviders", {"Type": "xmltv", "Path": os.path.join(d, "guide.xml"), "EnableAllTuners": True}, token,
            {"validateListings": "false", "validateLogin": "false"})
    tasks = req("GET", "/ScheduledTasks", token=token)
    guide = next(t for t in tasks if t.get("Key") == "RefreshGuide")
    req("POST", f"/ScheduledTasks/Running/{guide['Id']}", token=token)
    for _ in range(120):
        time.sleep(1)
        t = req("GET", f"/ScheduledTasks/{guide['Id']}", token=token)
        if t.get("State") == "Idle" and t.get("LastExecutionResult"):
            break
    tok, uid = login("user")
    # the test user may schedule recordings (Jellyfin: "Allow Live TV recording management")
    pol = req("GET", f"/Users/{uid}", token=token)["Policy"]
    if not pol.get("EnableLiveTvManagement"):
        pol["EnableLiveTvManagement"] = True
        req("POST", f"/Users/{uid}/Policy", pol, token)
    ch = req("GET", "/LiveTv/Channels", token=tok, params={"userId": uid})
    print("live TV channels:", ", ".join(c["Name"] for c in ch.get("Items", [])))


def fresh_guide():
    """The XMLTV test guide covers yesterday to two days ahead from when it was made: rebuild it (and refresh the
    server's guide) when less than a day is left, so the live TV checks do not fail on old test data."""
    import datetime
    import re
    path = os.path.join(MEDIA, "LiveTV", "guide.xml")
    if not os.path.exists(path):
        return
    with open(path, encoding="utf-8") as f:
        stops = re.findall(r'stop="(\d{14})', f.read())
    last = max(datetime.datetime.strptime(s, "%Y%m%d%H%M%S").replace(tzinfo=datetime.timezone.utc) for s in stops) if stops else None
    if last and last - datetime.datetime.now(datetime.timezone.utc) > datetime.timedelta(days=1):
        print("test TV guide ok until", last.strftime("%Y-%m-%d %H:%M UTC"))
        return
    sys.path.insert(0, HERE)
    import make_media
    make_media.make_livetv(False)
    wait_up()
    token, _ = login("admin")
    tasks = req("GET", "/ScheduledTasks", token=token)
    guide = next(t for t in tasks if t.get("Key") == "RefreshGuide")
    before = guide.get("LastExecutionResult", {}).get("EndTimeUtc")
    req("POST", f"/ScheduledTasks/Running/{guide['Id']}", token=token)
    for _ in range(120):
        time.sleep(1)
        t = req("GET", f"/ScheduledTasks/{guide['Id']}", token=token)
        if t.get("State") == "Idle" and t.get("LastExecutionResult", {}).get("EndTimeUtc") != before:
            break
    print("test TV guide rebuilt and refreshed")


def add_missing_libraries():
    """Adds libraries that a newer version of this script knows (e.g. Musik) to an existing test server."""
    wait_up()
    token, _ = login("admin")
    have = {f["Name"] for f in req("GET", "/Library/VirtualFolders", token=token)}
    added = []
    for name, ctype, sub in LIBRARIES:
        if name not in have and os.path.isdir(os.path.join(MEDIA, sub)):
            req("POST", "/Library/VirtualFolders",
                {"LibraryOptions": {"EnableRealtimeMonitor": False, "PreferredMetadataLanguage": "de", "MetadataCountryCode": "DE"}},
                token, {"name": name, "collectionType": ctype, "paths": os.path.join(MEDIA, sub), "refreshLibrary": "false"})
            added.append(name)
    req("POST", "/Library/Refresh", token=token)
    wait_scan(token)
    print("libraries added:", ", ".join(added) or "none", "- rescan done")


def rescan():
    wait_up()
    token, _ = login("admin")
    req("POST", "/Library/Refresh", token=token)
    wait_scan(token)
    print("rescan done")


def show():
    token, uid = login("user")
    views = req("GET", "/UserViews", token=token, params={"userId": uid})["Items"]
    for lib in views:
        items = req("GET", "/Items", token=token, params={
            "userId": uid, "ParentId": lib["Id"], "Recursive": "true", "IncludeItemTypes": "Movie,Series,Episode",
            "Fields": "ProviderIds,Path", "SortBy": "SortName"})
        print(f"{lib['Name']} ({lib.get('CollectionType')}): {items['TotalRecordCount']} items")
        for it in items["Items"]:
            extra = f"S{it.get('ParentIndexNumber')}E{it.get('IndexNumber')}" if it["Type"] == "Episode" else str(it.get("ProductionYear"))
            print(f"  [{it['Type']}] {it.get('SeriesName', '') + ' ' if it['Type'] == 'Episode' else ''}{it['Name']} {extra}  id={it['Id']}  ids={it.get('ProviderIds')}")


def all_steps():
    setup()
    start()
    init()


if __name__ == "__main__":
    cmd = sys.argv[1] if len(sys.argv) > 1 else "status"
    {"setup": setup, "init": init, "show": show, "rescan": rescan, "libraries": add_missing_libraries, "livetv": livetv, "guide": fresh_guide, "streams-start": streams_start,
     "streams-stop": streams_stop, "copy": copy_plugin, "start": start,
     "stop": stop, "status": status, "restart": restart, "all": all_steps}[cmd]()
