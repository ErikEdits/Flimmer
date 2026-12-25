"""Exercises every /Flimmer endpoint of the running test server (port 8198) and checks the response shapes.

Usage:  python -I -X utf8 test/api_test.py
Needs:  python -I test/jf_test.py start  (and setup/init once before)
Exit code 0 = all checks passed.
"""
import datetime
import json
import os
import sys
import urllib.error
import urllib.request

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import jf_test as jf  # noqa: E402

PLUGIN_ID = "0af2e7be-2b3c-4515-a00e-7c7b19ad5aa1"
RESULTS = []


def call(method, path, token=None, body=None, raw_body=None, params=None, device=None):
    """Returns (status, parsed json or text). device: own DeviceId (= own Jellyfin session)."""
    url = jf.BASE + path
    if params:
        url += "?" + urllib.parse.urlencode(params)
    data = raw_body if raw_body is not None else (json.dumps(body).encode() if body is not None else None)
    r = urllib.request.Request(url, data=data, method=method)
    r.add_header("Content-Type", "application/json")
    auth = jf.AUTH_HEADER if not device else jf.AUTH_HEADER.replace('DeviceId="flimmer-test-harness"', f'DeviceId="{device}"')
    r.add_header("Authorization", auth + (f', Token="{token}"' if token else ""))
    try:
        with urllib.request.urlopen(r, timeout=180) as resp:
            status, content = resp.status, resp.read()
    except urllib.error.HTTPError as e:
        status, content = e.code, e.read()
    text = content.decode("utf-8", "replace")
    try:
        return status, json.loads(text) if text else None
    except json.JSONDecodeError:
        return status, text


def check(name, ok, sample=None):
    RESULTS.append((name, bool(ok)))
    s = json.dumps(sample, ensure_ascii=False)[:600] if sample is not None else ""
    print(f"[{'PASS' if ok else 'FAIL'}] {name}" + (f"\n       {s}" if s else ""))


def keys_ok(obj, keys):
    return isinstance(obj, dict) and all(k in obj for k in keys)


def find_items(token, uid):
    res = jf.req("GET", "/Items", token=token, params={
        "userId": uid, "Recursive": "true", "IncludeItemTypes": "Movie,Series,Episode", "Fields": "ProviderIds"})
    by = {}
    for it in res["Items"]:
        if it["Type"] == "Movie":
            by.setdefault("movies", {})[it.get("ProviderIds", {}).get("Tmdb") or it["Name"]] = it
        elif it["Type"] == "Series":
            by.setdefault("series", {})[it.get("ProviderIds", {}).get("Tmdb") or it["Name"]] = it
        else:
            by.setdefault("episodes", []).append(it)
    return by


def main():
    jf.wait_up()
    token, uid = jf.login("user")
    admin, _ = jf.login("admin")
    items = find_items(token, uid)
    your_name = items["movies"]["372058"]
    testfilm = next(v for k, v in items["movies"].items() if not k.isdigit())
    one_piece = items["series"]["37854"]
    op_eps = sorted([e for e in items["episodes"] if e.get("SeriesId") == one_piece["Id"]],
                    key=lambda e: (e.get("ParentIndexNumber") or 0, e.get("IndexNumber") or 0))

    # --- auth
    st, _ = call("GET", "/Flimmer/Info")
    check("no token -> 401", st == 401, {"status": st})

    # --- 1 Info
    st, info = call("GET", "/Flimmer/Info", token)
    check("GET /Flimmer/Info", st == 200 and keys_ok(info, ["version", "features", "discordClientId", "jellyseerrUrl"])
          and "offlinePlayback" in info["features"], info)
    check("no own Discord id -> Flimmer default id", info.get("discordClientId") == "1585780276112654368", info)

    # --- 2 UserSettings
    settings = {"bufferSeconds": 120, "prebufferSeconds": 20, "audioLanguages": ["jpn", "ger"],
                "subtitle": {"font": "Arial", "size": 42, "color": "#FFFFFF"}, "note": "Größe ü"}
    st, _ = call("POST", "/Flimmer/UserSettings", token, settings)
    check("POST /Flimmer/UserSettings (object)", st == 204, {"status": st})
    st, got = call("GET", "/Flimmer/UserSettings", token)
    check("GET /Flimmer/UserSettings returns stored object", st == 200 and got == settings, got)
    st, err = call("POST", "/Flimmer/UserSettings", token, [1, 2, 3])
    check("POST /Flimmer/UserSettings (array) -> 400", st == 400, {"status": st, "body": err})
    st, err = call("POST", "/Flimmer/UserSettings", token, raw_body=b"{not json")
    check("POST /Flimmer/UserSettings (bad json) -> 400", st == 400, {"status": st})
    big = json.dumps({"x": "a" * 70000}).encode()
    st, err = call("POST", "/Flimmer/UserSettings", token, raw_body=big)
    check("POST /Flimmer/UserSettings (70 KB) -> 413", st == 413, {"status": st, "body": err})
    st, got = call("GET", "/Flimmer/UserSettings", admin)
    check("settings are per user (admin sees its own)", st == 200 and got != settings, got)

    # --- 3 Trailers
    def trailer_shape(lst):
        return isinstance(lst, list) and all(
            keys_ok(t, ["name", "site", "key", "url", "type", "official", "language"])
            and t["site"] == "YouTube" and t["type"] in ("Trailer", "Teaser")
            and t["url"] == "https://www.youtube.com/watch?v=" + t["key"] for t in lst)

    st, tr = call("GET", f"/Flimmer/Trailers/{your_name['Id']}", token)
    check(f"GET /Flimmer/Trailers (movie Your Name.) -> {len(tr) if isinstance(tr, list) else '?'} trailers",
          st == 200 and trailer_shape(tr) and len(tr) > 0 and all(t["official"] for t in tr), tr[:2] if isinstance(tr, list) else tr)
    st, tr = call("GET", f"/Flimmer/Trailers/{one_piece['Id']}", token)
    check(f"GET /Flimmer/Trailers (series One Piece) -> {len(tr) if isinstance(tr, list) else '?'} trailers",
          st == 200 and trailer_shape(tr), tr[:2] if isinstance(tr, list) else tr)
    st, tr2 = call("GET", f"/Flimmer/Trailers/{op_eps[0]['Id']}", token)
    check("GET /Flimmer/Trailers (episode -> series trailers)", st == 200 and tr2 == tr, {"count": len(tr2) if isinstance(tr2, list) else tr2})
    st, tr = call("GET", f"/Flimmer/Trailers/{testfilm['Id']}", token)
    check("GET /Flimmer/Trailers (no TMDb id) -> []", st == 200 and tr == [], tr)
    st, tr = call("GET", "/Flimmer/Trailers/00000000000000000000000000000001", token)
    check("GET /Flimmer/Trailers (unknown id) -> 404", st == 404, {"status": st})

    # --- 4 Calendar
    cal_keys = ["seriesId", "seriesName", "seasonNumber", "episodeNumber", "episodeName", "airDate", "overview", "inLibrary", "episodeId", "posterUrl"]
    st, cal = call("GET", "/Flimmer/Calendar", token)
    check(f"GET /Flimmer/Calendar (default range) -> {len(cal) if isinstance(cal, list) else '?'} entries",
          st == 200 and isinstance(cal, list) and all(keys_ok(c, cal_keys) for c in cal), cal[:2] if isinstance(cal, list) else cal)
    if isinstance(cal, list):
        local = [c for c in cal if c["inLibrary"]]
        print(f"       info: {len(local)} calendar entries are in the library" + (f", e.g. {local[0]['seriesName']} S{local[0]['seasonNumber']}E{local[0]['episodeNumber']} -> episodeId {local[0]['episodeId']}" if local else ""))
        check("calendar inLibrary entries carry an episodeId", all(c["episodeId"] for c in local) and all(not c["episodeId"] for c in cal if not c["inLibrary"]))
    today = datetime.date.today()
    st, cal2 = call("GET", "/Flimmer/Calendar", token, params={"start": (today - datetime.timedelta(days=30)).isoformat(), "end": (today + datetime.timedelta(days=60)).isoformat()})
    check(f"GET /Flimmer/Calendar (-30..+60) -> {len(cal2) if isinstance(cal2, list) else '?'} entries",
          st == 200 and isinstance(cal2, list) and all(keys_ok(c, cal_keys) for c in cal2), cal2[:1] if isinstance(cal2, list) else cal2)
    # One Piece S01E01 aired 1999: an old range must flag the local file as inLibrary.
    st, old = call("GET", "/Flimmer/Calendar", token, params={"start": "1999-10-01", "end": "1999-12-31"})
    check("GET /Flimmer/Calendar (1999, ended series window) -> 200", st == 200 and isinstance(old, list), {"count": len(old) if isinstance(old, list) else old})
    st, err = call("GET", "/Flimmer/Calendar", token, params={"start": "24.12.2026"})
    check("GET /Flimmer/Calendar (bad date) -> 400", st == 400, {"status": st})
    st, wide = call("GET", "/Flimmer/Calendar", token, params={"start": today.isoformat(), "end": (today + datetime.timedelta(days=400)).isoformat()})
    limit = (today + datetime.timedelta(days=90)).isoformat()
    check("GET /Flimmer/Calendar (400 days) is clamped to 90", st == 200 and all(c["airDate"] <= limit for c in wide), {"count": len(wide) if isinstance(wide, list) else wide})

    # --- 5 PublicImage
    st, pi = call("GET", f"/Flimmer/PublicImage/{op_eps[0]['Id']}", token)
    check("GET /Flimmer/PublicImage (episode)", st == 200 and keys_ok(pi, ["title", "subtitle", "posterUrl", "type"])
          and pi["type"] == "Episode" and pi["subtitle"].startswith("S1:E1") and (pi["posterUrl"] or "").startswith("https://image.tmdb.org/"), pi)
    st, pi = call("GET", f"/Flimmer/PublicImage/{your_name['Id']}", token)
    check("GET /Flimmer/PublicImage (movie)", st == 200 and pi["type"] == "Movie" and pi["subtitle"] == "2016"
          and (pi["posterUrl"] or "").startswith("https://image.tmdb.org/t/p/w500/"), pi)
    st, pi = call("GET", f"/Flimmer/PublicImage/{one_piece['Id']}", token)
    check("GET /Flimmer/PublicImage (series)", st == 200 and pi["type"] == "Series" and pi["posterUrl"], pi)
    st, pi = call("GET", f"/Flimmer/PublicImage/{testfilm['Id']}", token)
    check("GET /Flimmer/PublicImage (no TMDb -> posterUrl null)", st == 200 and pi["posterUrl"] is None, pi)

    # --- 6/7 Stats + OfflinePlayback
    for it in (your_name, op_eps[0], op_eps[1]):
        jf.req("POST", f"/UserPlayedItems/{it['Id']}", token=token, params={"userId": uid})
    now = datetime.datetime.now(datetime.timezone.utc).replace(microsecond=0)
    sessions = [
        {"itemId": op_eps[2]["Id"], "startedUtc": (now - datetime.timedelta(hours=3)).isoformat().replace("+00:00", "Z"),
         "endedUtc": (now - datetime.timedelta(hours=2, minutes=59)).isoformat().replace("+00:00", "Z"),
         "watchedTicks": 60 * 10_000_000, "positionTicks": 60 * 10_000_000, "played": True},
        {"itemId": testfilm["Id"], "startedUtc": (now - datetime.timedelta(hours=2)).isoformat().replace("+00:00", "Z"),
         "endedUtc": (now - datetime.timedelta(hours=1, minutes=59)).isoformat().replace("+00:00", "Z"),
         "watchedTicks": 45 * 10_000_000, "positionTicks": 45 * 10_000_000, "played": False},
    ]
    st, res = call("POST", "/Flimmer/OfflinePlayback", token, sessions)
    check("POST /Flimmer/OfflinePlayback (2 new)", st == 200 and res == {"accepted": 2}, res)
    st, res = call("POST", "/Flimmer/OfflinePlayback", token, sessions)
    check("POST /Flimmer/OfflinePlayback (same again -> deduped)", st == 200 and res == {"accepted": 0}, res)
    st, res = call("POST", "/Flimmer/OfflinePlayback", token, {"not": "an array"})
    check("POST /Flimmer/OfflinePlayback (object) -> 400", st == 400, {"status": st})
    st, log = call("GET", "/System/ActivityLog/Entries", admin, params={"limit": 20})
    entries = [e for e in (log or {}).get("Items", []) if "hat offline" in e.get("Name", "")]
    check("activity log has offline entries", st == 200 and len(entries) >= 2, [{k: e.get(k) for k in ("Name", "ShortOverview", "Type")} for e in entries[:2]])

    st, stats = call("GET", "/Flimmer/Stats", token)
    check("GET /Flimmer/Stats", st == 200 and keys_ok(stats, ["totalHours", "moviesWatched", "episodesWatched", "byGenre", "byMonth", "topSeries", "offlineHours"])
          and stats["moviesWatched"] >= 1 and stats["episodesWatched"] >= 2 and stats["totalHours"] > 0 and stats["offlineHours"] > 0
          and any(s["id"] == one_piece["Id"] for s in stats["topSeries"]), stats)

    # --- 8 SyncPlay chat (user and admin each get an own device/session for this part)
    check("GET /Flimmer/Info lists 'chat'", "chat" in call("GET", "/Flimmer/Info", token)[1]["features"])
    c = jf.creds()
    st, auth = call("POST", "/Users/AuthenticateByName", body={"Username": c["user"]["name"], "Pw": c["user"]["password"]}, device="flimmer-chat-user")
    utok = auth["AccessToken"]
    st, auth = call("POST", "/Users/AuthenticateByName", body={"Username": c["admin"]["name"], "Pw": c["admin"]["password"]}, device="flimmer-chat-admin")
    atok = auth["AccessToken"]
    call("POST", "/SyncPlay/Leave", utok, device="flimmer-chat-user")
    st, _ = call("POST", "/SyncPlay/New", utok, {"GroupName": "Flimmer Chat Test"}, device="flimmer-chat-user")
    st2, groups = call("GET", "/SyncPlay/List", utok, device="flimmer-chat-user")
    group = next((g for g in groups or [] if g.get("GroupName") == "Flimmer Chat Test"), None) if isinstance(groups, list) else None
    check("SyncPlay group created for the chat test", st in (200, 204) and group is not None, group)
    gid = (group or {}).get("GroupId", "00000000-0000-0000-0000-000000000000")
    msg_keys = ["id", "groupId", "userId", "userName", "text", "utc"]
    st, m1 = call("POST", f"/Flimmer/Chat/{gid}", utok, {"text": "  Hallo zusammen! \u00fc  "}, device="flimmer-chat-user")
    check("POST /Flimmer/Chat (1st message, trimmed)", st == 200 and keys_ok(m1, msg_keys) and m1["text"] == "Hallo zusammen! \u00fc"
          and m1["userId"] == uid and m1["groupId"] == gid.replace("-", ""), m1)
    st, m2 = call("POST", f"/Flimmer/Chat/{gid}", utok, {"text": "x" * 600}, device="flimmer-chat-user")
    check("POST /Flimmer/Chat (2nd message, cut to 500 chars, id increases)", st == 200 and keys_ok(m2, msg_keys)
          and len(m2["text"]) == 500 and m2["id"] > m1["id"], {k: m2.get(k) for k in ("id", "userName")} if isinstance(m2, dict) else m2)
    st, msgs = call("GET", f"/Flimmer/Chat/{gid}", utok, params={"since": 0}, device="flimmer-chat-user")
    check("GET /Flimmer/Chat?since=0 -> both, oldest first", st == 200 and isinstance(msgs, list)
          and [m["id"] for m in msgs] == [m1["id"], m2["id"]], [{"id": m["id"], "text": m["text"][:20]} for m in msgs] if isinstance(msgs, list) else msgs)
    st, msgs = call("GET", f"/Flimmer/Chat/{gid}", utok, device="flimmer-chat-user")
    check("GET /Flimmer/Chat (no since) -> both", st == 200 and isinstance(msgs, list) and len(msgs) == 2, {"count": len(msgs) if isinstance(msgs, list) else msgs})
    st, msgs = call("GET", f"/Flimmer/Chat/{gid}", utok, params={"since": m1["id"]}, device="flimmer-chat-user")
    check("GET /Flimmer/Chat?since=<first id> -> only the 2nd", st == 200 and isinstance(msgs, list)
          and [m["id"] for m in msgs] == [m2["id"]], [m["id"] for m in msgs] if isinstance(msgs, list) else msgs)
    st, err = call("POST", f"/Flimmer/Chat/{gid}", utok, {"text": "   "}, device="flimmer-chat-user")
    check("POST /Flimmer/Chat (empty text) -> 400", st == 400, {"status": st, "body": err})
    st, err = call("POST", f"/Flimmer/Chat/{gid}", utok, {"nope": 1}, device="flimmer-chat-user")
    check("POST /Flimmer/Chat (no text field) -> 400", st == 400, {"status": st})
    st, err = call("GET", f"/Flimmer/Chat/{gid}", atok, device="flimmer-chat-admin")
    check("GET /Flimmer/Chat (not in the group) -> 403", st == 403, {"status": st, "body": err})
    st, err = call("GET", "/Flimmer/Chat/00000000000000000000000000000002", utok, device="flimmer-chat-user")
    check("GET /Flimmer/Chat (unknown group) -> 404", st == 404, {"status": st})

    # --- 9 feature toggles (admin plugin config)
    cfg = jf.req("GET", f"/Plugins/{PLUGIN_ID}/Configuration", token=admin)
    check("GET plugin configuration (admin)", keys_ok(cfg, ["TmdbApiKey", "DiscordClientId", "JellyseerrUrl", "CalendarDaysAhead", "EnableTrailers", "EnableCalendar", "EnableStats", "EnableChat"]), cfg)
    st, _ = call("POST", f"/Plugins/{PLUGIN_ID}/Configuration", token, cfg)
    check("normal user cannot change plugin configuration", st in (401, 403), {"status": st})
    changed = dict(cfg, EnableTrailers=False, DiscordClientId="123456789012345678")
    jf.req("POST", f"/Plugins/{PLUGIN_ID}/Configuration", changed, token=admin)
    st, info = call("GET", "/Flimmer/Info", token)
    st2, _ = call("GET", f"/Flimmer/Trailers/{your_name['Id']}", token)
    check("disabled trailers: not in features, endpoint 404, discordClientId shown",
          "trailers" not in info["features"] and st2 == 404 and info["discordClientId"] == "123456789012345678", info)
    jf.req("POST", f"/Plugins/{PLUGIN_ID}/Configuration", dict(cfg, EnableChat=False), token=admin)
    st, info = call("GET", "/Flimmer/Info", token)
    st2, _ = call("GET", f"/Flimmer/Chat/{gid}", utok, device="flimmer-chat-user")
    check("disabled chat: not in features, endpoint 404", "chat" not in info["features"] and st2 == 404, {"features": info["features"], "status": st2})
    jf.req("POST", f"/Plugins/{PLUGIN_ID}/Configuration", cfg, token=admin)
    st, info = call("GET", "/Flimmer/Info", token)
    check("config restored", "trailers" in info["features"] and "chat" in info["features"], info)
    jf.req("POST", f"/Plugins/{PLUGIN_ID}/Configuration", dict(cfg, DiscordClientId="   "), token=admin)
    st, info = call("GET", "/Flimmer/Info", token)
    check("blank own Discord id -> Flimmer default id", info.get("discordClientId") == "1585780276112654368", info)
    jf.req("POST", f"/Plugins/{PLUGIN_ID}/Configuration", cfg, token=admin)
    call("POST", "/SyncPlay/Leave", utok, device="flimmer-chat-user")

    failed = [n for n, ok in RESULTS if not ok]
    print(f"\n{len(RESULTS) - len(failed)}/{len(RESULTS)} checks passed")
    if failed:
        print("FAILED:", *failed, sep="\n  ")
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
