"""Tests the plugin system of the Flimmer client. No Jellyfin server needed, nothing is shown on screen.

- builds the example plugins of the Flimmer-SDK (folder next to this repo) and packs them with werkzeuge/pack.ps1
- makes broken packages on purpose (no DLL, zip slip, wrong apiVersion, bad id, no zip, no plugin class)
- serves a catalog (katalog.json) on 127.0.0.1:8201
- runs Flimmer.exe --selftest plugins / plugins2 / plugins-crash-start / plugins-crash / plugins-safe
  with a throw-away profile in test/plugin-home

    python -I test\\plugin_test.py [--sdk ..\\flimmer-sdk] [--ui]

--ui: afterwards pictures of the plugin pages (offscreen) with the logged-in profile of client_selftest.py
      (test/client-home) and the test server on port 8198. Pictures: test/plugin-ui-home/out
"""
import argparse, hashlib, http.server, json, os, shutil, subprocess, sys, tempfile, threading, zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
EXE = ROOT / "client" / "Flimmer" / "bin" / "Debug" / "net10.0-windows10.0.19041.0" / "Flimmer.exe"
HOME = ROOT / "test" / "plugin-home"
PKG = ROOT / "test" / "plugin-pakete"
PORT = 8201
BASE = f"http://127.0.0.1:{PORT}/"


def run(cmd, **kw):
    r = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", **kw)
    if r.returncode != 0:
        print(r.stdout[-3000:], r.stderr[-3000:])
        raise SystemExit(f"failed: {cmd}")
    return r.stdout


def pack(sdk, project):
    out = run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(sdk / "werkzeuge" / "pack.ps1"), str(project), "-Ausgabe", str(PKG), "-Url", BASE])
    return [l for l in out.splitlines() if l.startswith("Fertig")][0]


def sha(p):
    return hashlib.sha256(Path(p).read_bytes()).hexdigest()


def make_zip(name, files):
    """files: {name in zip: bytes}"""
    with zipfile.ZipFile(PKG / name, "w") as z:
        for n, data in files.items():
            z.writestr(n, data)


def manifest(**kw):
    m = dict(id="flimmer.test.x", name="Test", version="1.0.0", author="Test", description="", apiVersion="1.0", entry="Test.dll", permissions=[])
    m.update(kw)
    return json.dumps(m, ensure_ascii=False).encode("utf-8")


def build_packages(sdk):
    if PKG.exists():
        shutil.rmtree(PKG)
    PKG.mkdir(parents=True)
    run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(sdk / "werkzeuge" / "sdk-abgleichen.ps1"), "-Flimmer", str(ROOT)])
    for ex in sorted((sdk / "beispiele").iterdir()):
        if (ex / "plugin.json").exists():
            print(" ", pack(sdk, ex))
    # Hallo Welt 1.0.1 (update while running)
    with tempfile.TemporaryDirectory() as t:
        copy = Path(t) / "HalloWelt"
        shutil.copytree(sdk / "beispiele" / "HalloWelt", copy, ignore=shutil.ignore_patterns("bin", "obj"))
        m = json.loads((copy / "plugin.json").read_text(encoding="utf-8"))
        m["version"] = "1.0.1"
        (copy / "plugin.json").write_text(json.dumps(m, ensure_ascii=False, indent=2), encoding="utf-8")
        proj = (copy / "HalloWelt.csproj").read_text(encoding="utf-8").replace("..\\..\\sdk\\", str(sdk / "sdk") + "\\")
        (copy / "HalloWelt.csproj").write_text(proj, encoding="utf-8")
        print(" ", pack(sdk, copy))
    # test-only plugins
    tests = ROOT / "test" / "plugins"
    for name, pid in (("Absturz", "flimmer.test.absturz"), ("OhneKlasse", "flimmer.test.ordner")):
        out = Path(tempfile.mkdtemp())
        run(["dotnet", "build", str(tests / name / f"{name}.csproj"), "-c", "Release", "-o", str(out), "--nologo", "-v", "q"])
        dll = (out / f"{name}.dll").read_bytes()
        shutil.rmtree(out, ignore_errors=True)
        man = manifest(id=pid, name=name, entry=f"{name}.dll")
        if name == "Absturz":
            make_zip(f"{pid}_1.0.0.flimmer-plugin", {"plugin.json": man, f"{name}.dll": dll})
        else:  # inside one top folder
            make_zip("ordner.flimmer-plugin", {"OhneKlasse/plugin.json": man, f"OhneKlasse/{name}.dll": dll})
    # broken on purpose
    hallo = zipfile.ZipFile(PKG / "flimmer.beispiel.hallowelt_1.0.0.flimmer-plugin")
    hallo_dll = hallo.read("HalloWelt.dll")
    make_zip("kaputt-ohne-dll.flimmer-plugin", {"plugin.json": manifest(id="flimmer.test.ohnedll")})
    make_zip("zipslip.flimmer-plugin", {"plugin.json": manifest(id="flimmer.test.zipslip", entry="HalloWelt.dll"), "HalloWelt.dll": hallo_dll, "../boese.txt": b"nein"})
    make_zip("api2.flimmer-plugin", {"plugin.json": manifest(id="flimmer.test.api2", entry="HalloWelt.dll", apiVersion="2.0"), "HalloWelt.dll": hallo_dll})
    make_zip("api19.flimmer-plugin", {"plugin.json": manifest(id="flimmer.test.api19", entry="HalloWelt.dll", apiVersion="1.9"), "HalloWelt.dll": hallo_dll})
    make_zip("falsche-id.flimmer-plugin", {"plugin.json": manifest(id="Falsche ID!", entry="HalloWelt.dll"), "HalloWelt.dll": hallo_dll})
    (PKG / "keine-zip.flimmer-plugin").write_bytes(b"das ist keine zip-datei" * 10)
    # catalog
    z = PKG / "flimmer.beispiel.zufallsreihe_1.0.0.flimmer-plugin"
    f = PKG / "flimmer.beispiel.farbschema_1.0.0.flimmer-plugin"
    catalog = [
        {"id": "flimmer.beispiel.zufallsreihe", "name": "Zufällige Reihe", "author": "ErikEdits", "description": "Test", "permissions": ["server"],
         "versions": [{"version": "1.0.0", "apiVersion": "1.0", "url": BASE + z.name, "sha256": sha(z), "changelog": "erste Version", "timestamp": "2027-01-02T12:00:00Z"},
                      {"version": "2.0.0", "apiVersion": "2.0", "url": BASE + "gibtsnicht.flimmer-plugin", "sha256": "00"}]},
        {"id": "flimmer.beispiel.hallowelt", "name": "Hallo Welt", "author": "ErikEdits", "description": "falsche Prüfsumme",
         "versions": [{"version": "1.0.2", "apiVersion": "1.0", "url": BASE + "flimmer.beispiel.hallowelt_1.0.1.flimmer-plugin", "sha256": "ab" * 32}]},
        {"id": "flimmer.test.falschesid", "name": "Falsches Paket", "author": "Test", "description": "Paket passt nicht zum Eintrag",
         "versions": [{"version": "1.0.0", "apiVersion": "1.0", "url": BASE + f.name, "sha256": sha(f)}]},
    ]
    (PKG / "katalog.json").write_text(json.dumps(catalog, ensure_ascii=False, indent=2), encoding="utf-8")


class Quiet(http.server.SimpleHTTPRequestHandler):
    def __init__(self, *a, **kw):
        super().__init__(*a, directory=str(PKG), **kw)

    def log_message(self, *a):
        pass


def phase(name, env, extra=(), expect=0):
    r = subprocess.run([str(EXE), "--selftest", name, *extra], env=env, timeout=300)
    report = HOME / f"selftest-{name}.txt"
    print(f"===== {name} (exit {r.returncode}, expected {expect}) =====")
    if report.exists():
        print(report.read_text(encoding="utf-8-sig"))
    return 0 if r.returncode == expect else 1


UI_SCRIPT = """size:1400x860
wait:5
scrollto:5000
wait:2
snap:out/startseite-mit-reihe.png
page:plugins
wait:1
snap:out/plugins-installiert.png
page:plugincatalog
wait:3
snap:out/plugins-katalog.png
page:pluginrepos
wait:1
snap:out/plugins-repositorys.png
page:pluginpage:Hallo
wait:1
snap:out/plugin-hallowelt.png
page:pluginpage:XAML
wait:1
snap:out/plugin-xamlseite.png
page:pluginon:flimmer.beispiel.farbschema
page:pluginon:flimmer.beispiel.eigenestartseite
page:home
wait:4
snap:out/plugin-eigene-startseite.png
page:pluginoff:flimmer.beispiel.eigenestartseite
page:home
wait:5
snap:out/plugin-farbschema.png
page:pluginoff:flimmer.beispiel.farbschema
page:settings
wait:2
scrollto:99999
wait:1
snap:out/einstellungen.png
page:play:Testfilm Eins
wait:8
controls
wait:1
snapctl:out/player-schlaftimer-knopf.png
wait:12
exit
"""


def ui(env):
    sys.path.insert(0, str(ROOT / "test"))
    import jf_test as jf
    ui_home = ROOT / "test" / "plugin-ui-home"
    if ui_home.exists():
        shutil.rmtree(ui_home)
    src = ROOT / "test" / "client-home"
    if not (src / "servers.json").exists():
        raise SystemExit("test/client-home has no login: run client_selftest.py first")
    shutil.copytree(src, ui_home, ignore=shutil.ignore_patterns("downloads", "offline", "logs", "selftest-*", "cache"))
    for d in ("plugins", "plugin-data"):
        shutil.copytree(HOME / d, ui_home / d)
    (ui_home / "ui.txt").write_text(UI_SCRIPT, encoding="utf-8")
    started = not jf.is_running()
    if started:
        jf.start()
    try:
        jf.wait_up()
        e = dict(env, FLIMMER_HOME=str(ui_home), FLIMMER_SCRIPT=str(ui_home / "ui.txt"))
        r = subprocess.run([str(EXE)], env=e, timeout=300)
        print("ui run exit", r.returncode)
        for f in sorted((ui_home / "out").glob("*.png")):
            print("  ", f.name)
        logs = "\n".join(f.read_text(encoding="utf-8", errors="replace") for f in (ui_home / "logs").glob("*.log"))
        for want in ("plugin flimmer.beispiel.schlaftimer: spielt: Testfilm Eins", "plugin flimmer.beispiel.hallowelt: gestartet"):
            print("  log:", want, "->", "OK" if want in logs else "MISSING")
    finally:
        if started:
            jf.stop()


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser()
    ap.add_argument("--sdk", default=str(ROOT.parent / "flimmer-sdk"))
    ap.add_argument("--ui", action="store_true")
    args = ap.parse_args()
    sdk = Path(args.sdk).resolve()
    print("building packages ...")
    build_packages(sdk)
    if HOME.exists():
        shutil.rmtree(HOME)
    HOME.mkdir(parents=True)
    env = dict(os.environ)
    for k in list(env):
        if k.startswith("FLIMMER_"):
            env.pop(k)
    env.update(FLIMMER_HOME=str(HOME), FLIMMER_SILENT="1", FLIMMER_OFFSCREEN="1", FLIMMER_TEST_PLUGINS=str(PKG), FLIMMER_TEST_CATALOG=BASE + "katalog.json")
    srv = http.server.ThreadingHTTPServer(("127.0.0.1", PORT), Quiet)
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    try:
        rc = phase("plugins", env)
        dev = sdk / "beispiele" / "XamlSeite" / "bin" / "Release" / "net10.0-windows"
        rc |= phase("plugins2", dict(env, FLIMMER_PLUGIN_DEV=str(dev)))
        rc |= phase("plugins-crash-start", env, expect=99)
        lock = HOME / "plugins" / ".start"
        print("lock file after the crash:", lock.read_text(encoding="utf-8").strip() if lock.exists() else "(missing)")
        rc |= phase("plugins-crash", env)
        rc |= phase("plugins-safe", env, extra=("--ohne-plugins",))
        lock.write_text("", encoding="utf-8")  # crash while loading, plugin unknown
        rc |= phase("plugins-safe", env)
        if args.ui and rc == 0:
            ui(env)
    finally:
        srv.shutdown()
    print("PLUGIN TEST", "OK" if rc == 0 else "FAILED")
    return rc


if __name__ == "__main__":
    sys.exit(main())
