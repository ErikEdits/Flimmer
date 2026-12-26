"""Runs the Flimmer client's headless self test against the TEST server (port 8198) only.

Phase online  -> login, browse, stream, download
Phase offline -> test server stopped, local playback + offline progress
Phase sync    -> test server started again, progress/favourites/sessions sent

Uses a throw-away client profile (FLIMMER_HOME) in test/client-home. Passwords are never printed.
"""
import io, json, os, shutil, subprocess, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
EXE = ROOT / "client" / "Flimmer" / "bin" / "Debug" / "net10.0-windows10.0.19041.0" / "Flimmer.exe"
HOME = ROOT / "test" / "client-home"
JF = [sys.executable, "-I", str(ROOT / "test" / "jf_test.py")]


def wait_ready(seconds=120):
    import time, urllib.request
    end = time.time() + seconds
    while time.time() < end:
        try:
            with urllib.request.urlopen("http://127.0.0.1:8198/System/Info/Public", timeout=3) as r:
                if r.status == 200:
                    return
        except Exception:
            pass
        time.sleep(1)


def phase(name, env):
    r = subprocess.run([str(EXE), "--selftest", name], env=env, timeout=600)
    report = HOME / f"selftest-{name}.txt"
    print(f"===== {name} (exit {r.returncode}) =====")
    print(report.read_text(encoding="utf-8-sig") if report.exists() else "(no report)")
    return r.returncode


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    creds = json.loads((ROOT / "test" / "test-user.json").read_text(encoding="utf-8"))
    if HOME.exists():
        shutil.rmtree(HOME)
    HOME.mkdir(parents=True)
    env = dict(os.environ)
    env.update(FLIMMER_HOME=str(HOME), FLIMMER_TEST_SERVER="http://127.0.0.1:8198",
               FLIMMER_TEST_USER=creds["user"]["name"], FLIMMER_TEST_PASS=creds["user"]["password"],
               FLIMMER_TEST_ADMIN=creds["admin"]["name"], FLIMMER_TEST_ADMIN_PASS=creds["admin"]["password"])
    # fake TV + fake Chromecast on 127.0.0.1 (cast test); the relay listens on 127.0.0.1 only, mpv plays without sound
    env.update(FLIMMER_SSDP_EXTRA="127.0.0.1:19000", FLIMMER_MDNS_EXTRA="127.0.0.1:15353", FLIMMER_CAST_BIND="127.0.0.1", FLIMMER_SILENT="1")
    fake = subprocess.Popen([sys.executable, "-I", str(ROOT / "test" / "fake_cast.py")])
    # downloads go into the throw-away profile, not into the user's Videos folder
    (HOME / "settings.json").write_text(json.dumps({"DownloadFolder": str(HOME / "downloads")}), encoding="utf-8")

    subprocess.run(JF + ["start"], check=True)
    wait_ready()
    subprocess.run(JF + ["guide"], check=True)
    rc = phase("online", env)
    subprocess.run(JF + ["stop"], check=True)
    rc |= phase("offline", env)
    subprocess.run(JF + ["start"], check=True)
    wait_ready()
    rc |= phase("sync", env)
    fake.terminate()
    print("RESULT:", "ALL OK" if rc == 0 else "FAILURES")
    return rc


if __name__ == "__main__":
    sys.exit(main())
