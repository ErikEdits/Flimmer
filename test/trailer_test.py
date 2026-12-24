"""Trailer downloads of the Flimmer Companion plugin, against the TEST server (port 8198) only.

    python -I test/trailer_test.py --install     # plugin downloads its own yt-dlp + deno (official GitHub releases)
    python -I test/trailer_test.py <path-to-yt-dlp>

Switches the plugin to "download", loads the trailer of one test movie, checks the list entry,
the signed play link (with range requests) and the clean-up of trailers whose title is gone,
then switches back to "stream" and checks that the stored trailers are removed again.
"""
import json
import os
import shutil
import sys
import urllib.error
import urllib.request
import uuid

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import jf_test as jf  # noqa: E402

PLUGIN = "0af2e7be-2b3c-4515-a00e-7c7b19ad5aa1"
results = []


def check(name, ok, detail=""):
    results.append(ok)
    print(("OK  " if ok else "FAIL") + f" {name}" + (f" - {detail}" if detail else ""))


def raw_get(url, headers=None):
    r = urllib.request.Request(url, headers=headers or {})
    try:
        with urllib.request.urlopen(r, timeout=120) as resp:
            return resp.status, dict(resp.headers), resp.read()
    except urllib.error.HTTPError as e:
        return e.code, dict(e.headers), b""


def run_task(admin, key):
    tasks = jf.req("GET", "/ScheduledTasks", token=admin)
    task = next(t for t in tasks if t.get("Key") == key)
    jf.req("POST", f"/ScheduledTasks/Running/{task['Id']}", token=admin)
    import time
    for _ in range(300):
        time.sleep(1)
        t = jf.req("GET", f"/ScheduledTasks/{task['Id']}", token=admin)
        if t.get("State") == "Idle" and t.get("LastExecutionResult"):
            return t["LastExecutionResult"]
    return None


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    install = "--install" in sys.argv
    ytdlp = "" if install else (sys.argv[1] if len(sys.argv) > 1 else shutil.which("yt-dlp") or "")
    admin, _ = jf.login("admin")
    user, uid = jf.login("user")

    cfg = jf.req("GET", f"/Plugins/{PLUGIN}/Configuration", token=admin)
    cfg.update(TrailerMode="download", TrailerMaxHeight=720, YtDlpPath=ytdlp, EnableTrailers=True)
    jf.req("POST", f"/Plugins/{PLUGIN}/Configuration", cfg, token=admin)
    if install:
        import time
        jf.req("POST", "/Flimmer/Trailers/YtDlp", token=admin)
        st = {}
        for _ in range(360):  # slow lines need minutes for ~60 MB
            time.sleep(5)
            st = jf.req("GET", "/Flimmer/Trailers/Status", token=admin)
            if not st.get("installing"):
                break
        check("yt-dlp + deno installed by the plugin", bool(st.get("ytDlp")) and bool(st.get("deno")) and not st.get("installError"),
              f"yt-dlp {st.get('ytDlp')}, deno {st.get('deno')}, error {st.get('installError')}")
    info = jf.req("GET", "/Flimmer/Info", token=user)
    check("feature trailerFiles announced", "trailerFiles" in info.get("features", []), str(info.get("features")))

    st = jf.req("GET", "/Flimmer/Trailers/Status", token=admin)
    check("status: yt-dlp found", bool(st.get("ytDlp")), f"{st.get('ytDlp')} ({st.get('ytDlpPath')})")
    check("status: deno found", bool(st.get("deno")), str(st.get("deno")))
    try:
        jf.req("GET", "/Flimmer/Trailers/Status", token=user)
        check("status: admins only", False)
    except urllib.error.HTTPError as e:
        check("status: admins only", e.code in (401, 403), str(e.code))

    movies = jf.req("GET", f"/Items", token=user, params={"userId": uid, "includeItemTypes": "Movie", "recursive": "true"})["Items"]
    movie = next(m for m in movies if m["Name"] == "Suzume")
    r = urllib.request.Request(jf.BASE + f"/Flimmer/Trailers/{movie['Id']}/Download", data=b"", method="POST",
                               headers={"Authorization": jf.AUTH_HEADER + f', Token="{admin}"'})
    with urllib.request.urlopen(r, timeout=1800) as resp:  # a trailer download can take minutes
        res = json.loads(resp.read())
    check("trailer downloaded to the server", res.get("downloaded") is True, json.dumps(res.get("info"), ensure_ascii=False)[:200])

    trailers = jf.req("GET", f"/Flimmer/Trailers/{movie['Id']}", token=user)
    first = trailers[0] if trailers else {}
    check("list: server copy comes first", first.get("site") == "Server" or first.get("Site") == "Server", json.dumps(first)[:160])
    url = jf.BASE + (first.get("url") or first.get("Url") or "")
    status, headers, body = raw_get(url, {"Range": "bytes=0-1023"})
    check("signed link plays without login (range request)", status == 206 and len(body) == 1024 and headers.get("Content-Type") == "video/mp4", f"{status} {headers.get('Content-Range')}")
    status, _, body = raw_get(url)
    check("whole file is an MP4", status == 200 and body[4:8] == b"ftyp", f"{len(body) / 1e6:.1f} MB")
    bad = url.replace("sig=", "sig=0")
    check("wrong signature is refused", raw_get(bad)[0] == 403)
    check("file endpoint needs login", raw_get(jf.BASE + f"/Flimmer/Trailers/{movie['Id']}/File")[0] in (401, 403))

    st = jf.req("GET", "/Flimmer/Trailers/Status", token=admin)
    check("status counts the trailer", st.get("count", 0) >= 1, f"{st.get('count')} trailers, {st.get('bytes', 0) / 1e6:.1f} MB")

    # a title that is gone from the library: its trailer folder must disappear
    ghost = os.path.join(st["folder"], uuid.uuid4().hex)
    os.makedirs(ghost)
    with open(os.path.join(ghost, "trailer.mp4"), "wb") as f:
        f.write(b"x")
    result = run_task(admin, "FlimmerTrailerDownloads")
    check("daily task ran", result is not None and result.get("Status") == "Completed", str(result and result.get("Status")))
    check("trailer of a removed title is deleted", not os.path.exists(ghost))
    check("trailer of an existing title stays", os.path.exists(os.path.join(st["folder"], movie["Id"].replace("-", ""), "trailer.mp4")))

    # back to streaming: stored trailers go away on the next run
    cfg["TrailerMode"] = "stream"
    jf.req("POST", f"/Plugins/{PLUGIN}/Configuration", cfg, token=admin)
    trailers = jf.req("GET", f"/Flimmer/Trailers/{movie['Id']}", token=user)
    check("stream mode: no server entry", all((t.get("site") or t.get("Site")) != "Server" for t in trailers))
    run_task(admin, "FlimmerTrailerDownloads")
    st = jf.req("GET", "/Flimmer/Trailers/Status", token=admin)
    check("stream mode: stored trailers removed", st.get("count") == 0, f"{st.get('count')} left")

    print("RESULT:", "ALL OK" if all(results) else f"{results.count(False)} FAILED")
    return 0 if all(results) else 1


if __name__ == "__main__":
    sys.exit(main())
