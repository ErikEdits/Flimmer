"""Fake cast devices for the Flimmer self test (only on 127.0.0.1, nothing visible, no sound).

  DLNA TV        "Test-Fernseher"   description http://127.0.0.1:8210/desc.xml, SSDP answers on udp 127.0.0.1:19000
  Chromecast     "Test-Chromecast"  CASTV2 over TLS on 127.0.0.1:8211, mDNS answers on udp 127.0.0.1:15353
  GET http://127.0.0.1:8210/state      -> JSON with what both devices received and fetched
  GET http://127.0.0.1:8210/end        -> the TV reaches the end of the video (to test "next episode")
  GET http://127.0.0.1:8210/reset      -> clears the state

Both devices really fetch the URL they are given (first 256 KB; for HLS the playlist, the variant and the first segment),
so the test sees that Flimmer's relay hands out the video.
"""
import json, os, re, socket, ssl, struct, subprocess, sys, threading, time, urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urljoin
from xml.sax.saxutils import unescape

HERE = os.path.dirname(os.path.abspath(__file__))
STATE_LOCK = threading.Lock()

def fresh():
    return {
        "dlna": {"uri": None, "meta": None, "state": "NO_MEDIA_PRESENT", "seek": None, "volume": None, "actions": [], "fetch": None},
        "cast": {"connected": False, "launched": False, "load": None, "state": "IDLE", "seek": None, "volume": None, "types": [], "fetch": None},
    }
STATE = fresh()

def fetch(url, key):
    """Fetches like a TV would; records status, type and byte count."""
    rec = {"url": url}
    try:
        req = urllib.request.Request(url, headers={"Range": "bytes=0-262143", "User-Agent": "FakeTV/1.0"})
        with urllib.request.urlopen(req, timeout=60) as r:
            body = r.read(262144)
            rec.update(status=r.status, type=r.headers.get("Content-Type"), bytes=len(body))
            if ".m3u8" in url or (r.headers.get("Content-Type") or "").lower().find("mpegurl") >= 0:
                text = body.decode("utf-8", "replace")
                lines = [l for l in text.splitlines() if l and not l.startswith("#")]
                rec["playlist"] = text[:300]
                if lines:
                    sub = urljoin(url, lines[0])
                    with urllib.request.urlopen(urllib.request.Request(sub), timeout=120) as r2:
                        t2 = r2.read().decode("utf-8", "replace")
                    segs = [l for l in t2.splitlines() if l and not l.startswith("#")]
                    if segs:
                        with urllib.request.urlopen(urllib.request.Request(urljoin(sub, segs[0])), timeout=180) as r3:
                            seg = r3.read()
                            rec.update(segment_status=r3.status, segment_bytes=len(seg))
    except Exception as e:
        rec["error"] = str(e)
    with STATE_LOCK:
        STATE[key]["fetch"] = rec

# ---------------------------------------------------------------- DLNA renderer

class Tv:
    pos = 0.0
    since = None
    duration = 90.0

    @classmethod
    def position(cls):
        p = cls.pos
        if STATE["dlna"]["state"] == "PLAYING" and cls.since:
            p += time.time() - cls.since
        return min(p, cls.duration)

def hms(s):
    s = int(s)
    return "%d:%02d:%02d" % (s // 3600, s // 60 % 60, s % 60)

DESC = """<?xml version="1.0"?>
<root xmlns="urn:schemas-upnp-org:device-1-0"><specVersion><major>1</major><minor>0</minor></specVersion>
<device><deviceType>urn:schemas-upnp-org:device:MediaRenderer:1</deviceType><friendlyName>Test-Fernseher</friendlyName>
<manufacturer>Flimmer Test</manufacturer><modelName>Fake TV 1</modelName><UDN>uuid:fake-tv-0001</UDN>
<serviceList>
<service><serviceType>urn:schemas-upnp-org:service:AVTransport:1</serviceType><serviceId>urn:upnp-org:serviceId:AVTransport</serviceId><controlURL>/ctl/av</controlURL><eventSubURL>/evt/av</eventSubURL><SCPDURL>/av.xml</SCPDURL></service>
<service><serviceType>urn:schemas-upnp-org:service:RenderingControl:1</serviceType><serviceId>urn:upnp-org:serviceId:RenderingControl</serviceId><controlURL>/ctl/rc</controlURL><eventSubURL>/evt/rc</eventSubURL><SCPDURL>/rc.xml</SCPDURL></service>
</serviceList></device></root>"""

def soap_reply(action, service, inner=""):
    return ('<?xml version="1.0"?><s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" '
            's:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/"><s:Body>'
            f'<u:{action}Response xmlns:u="urn:schemas-upnp-org:service:{service}:1">{inner}</u:{action}Response></s:Body></s:Envelope>')

class Handler(BaseHTTPRequestHandler):
    def log_message(self, *a): pass

    def send(self, code, body, ctype="text/xml; charset=utf-8"):
        b = body.encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(b)))
        self.end_headers()
        self.wfile.write(b)

    def do_GET(self):
        if self.path == "/desc.xml":
            return self.send(200, DESC)
        if self.path == "/state":
            with STATE_LOCK:
                s = json.loads(json.dumps(STATE))
            s["dlna"]["position"] = Tv.position()
            return self.send(200, json.dumps(s), "application/json")
        if self.path == "/end":
            # like a real TV: play the last seconds, then stop by itself
            with STATE_LOCK:
                Tv.pos, Tv.since = Tv.duration - 3, time.time()
                STATE["dlna"]["state"] = "PLAYING"
            def finish():
                time.sleep(3.5)
                with STATE_LOCK:
                    Tv.pos, Tv.since = 0.0, None
                    STATE["dlna"]["state"] = "STOPPED"
            threading.Thread(target=finish, daemon=True).start()
            return self.send(200, "ok", "text/plain")
        if self.path == "/reset":
            with STATE_LOCK:
                for k, v in fresh().items():   # in place: open Chromecast connections keep their reference
                    STATE[k].clear(); STATE[k].update(v)
            Tv.pos, Tv.since = 0.0, None
            return self.send(200, "ok", "text/plain")
        self.send(404, "no")

    def do_POST(self):
        body = self.rfile.read(int(self.headers.get("Content-Length", 0))).decode("utf-8", "replace")
        action = (self.headers.get("SOAPAction") or "").strip('"').split("#")[-1]
        def arg(name):
            m = re.search(f"<{name}>(.*?)</{name}>", body, re.S)
            return unescape(m.group(1)) if m else None
        d = STATE["dlna"]
        with STATE_LOCK:
            d["actions"].append(action)
        if self.path == "/ctl/rc":
            if action == "SetVolume":
                d["volume"] = int(arg("DesiredVolume"))
            if action == "GetVolume":
                return self.send(200, soap_reply(action, "RenderingControl", f"<CurrentVolume>{d['volume'] or 25}</CurrentVolume>"))
            return self.send(200, soap_reply(action, "RenderingControl"))
        if action == "SetAVTransportURI":
            d["uri"], d["meta"] = arg("CurrentURI"), arg("CurrentURIMetaData")
            d["state"] = "STOPPED"
            Tv.pos, Tv.since = 0.0, None
        elif action == "Play":
            if d["uri"] and d["state"] != "PLAYING":
                if d["fetch"] is None or d["fetch"].get("url") != d["uri"]:
                    threading.Thread(target=fetch, args=(d["uri"], "dlna"), daemon=True).start()
                d["state"], Tv.since = "PLAYING", time.time()
        elif action == "Pause":
            Tv.pos, Tv.since = Tv.position(), None
            d["state"] = "PAUSED_PLAYBACK"
        elif action == "Stop":
            Tv.pos, Tv.since = 0.0, None
            d["state"] = "STOPPED"
        elif action == "Seek":
            t = arg("Target") or "0:00:00"
            h, m, s = t.split(":")
            Tv.pos = int(h) * 3600 + int(m) * 60 + float(s)
            if d["state"] == "PLAYING": Tv.since = time.time()
            d["seek"] = t
        elif action == "GetTransportInfo":
            return self.send(200, soap_reply(action, "AVTransport",
                f"<CurrentTransportState>{d['state']}</CurrentTransportState><CurrentTransportStatus>OK</CurrentTransportStatus><CurrentSpeed>1</CurrentSpeed>"))
        elif action == "GetPositionInfo":
            return self.send(200, soap_reply(action, "AVTransport",
                f"<Track>1</Track><TrackDuration>{hms(Tv.duration)}</TrackDuration><RelTime>{hms(Tv.position())}</RelTime><AbsTime>NOT_IMPLEMENTED</AbsTime>"))
        self.send(200, soap_reply(action, "AVTransport"))

def ssdp():
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.bind(("127.0.0.1", 19000))
    while True:
        data, addr = s.recvfrom(4096)
        if b"M-SEARCH" in data:
            s.sendto(b"HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=1800\r\nLOCATION: http://127.0.0.1:8210/desc.xml\r\n"
                     b"ST: urn:schemas-upnp-org:device:MediaRenderer:1\r\nUSN: uuid:fake-tv-0001::urn:schemas-upnp-org:device:MediaRenderer:1\r\n\r\n", addr)

# ---------------------------------------------------------------- Chromecast mDNS

def dns_name(n):
    out = b""
    for part in n.split("."):
        out += bytes([len(part)]) + part.encode()
    return out + b"\0"

def rr(name, rtype, data, ttl=120):
    return dns_name(name) + struct.pack(">HHIH", rtype, 0x8001, ttl, len(data)) + data

def mdns():
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.bind(("127.0.0.1", 15353))
    svc, inst, host = "_googlecast._tcp.local", "Test-Chromecast-fake01._googlecast._tcp.local", "fake01.local"
    txt = b"".join(bytes([len(x)]) + x for x in [b"id=fakecast01", b"fn=Test-Chromecast", b"md=Chromecast Fake"])
    answers = [rr(svc, 12, dns_name(inst))]
    extra = [rr(inst, 33, struct.pack(">HHH", 0, 0, 8211) + dns_name(host)), rr(inst, 16, txt), rr(host, 1, socket.inet_aton("127.0.0.1"))]
    while True:
        data, addr = s.recvfrom(4096)
        if b"_googlecast" in data:
            head = struct.pack(">HHHHHH", 0, 0x8400, 0, len(answers), 0, len(extra))
            s.sendto(head + b"".join(answers) + b"".join(extra), addr)

# ---------------------------------------------------------------- Chromecast CASTV2

def varint(v):
    out = b""
    while v >= 0x80:
        out += bytes([(v & 0x7F) | 0x80]); v >>= 7
    return out + bytes([v])

def pb_msg(src, dst, ns, payload):
    def s(field, val):
        b = val.encode()
        return varint(field << 3 | 2) + varint(len(b)) + b
    return varint(1 << 3) + varint(0) + s(2, src) + s(3, dst) + s(4, ns) + varint(5 << 3) + varint(0) + s(6, json.dumps(payload))

def pb_read(b):
    i, out = 0, {}
    while i < len(b):
        key, shift = 0, 0
        while True:
            c = b[i]; i += 1; key |= (c & 0x7F) << shift; shift += 7
            if not c & 0x80: break
        field, wire = key >> 3, key & 7
        if wire == 0:
            while b[i] & 0x80: i += 1
            i += 1
        else:
            ln, shift = 0, 0
            while True:
                c = b[i]; i += 1; ln |= (c & 0x7F) << shift; shift += 7
                if not c & 0x80: break
            out[field] = b[i:i + ln].decode("utf-8", "replace"); i += ln
    return out.get(2, ""), out.get(3, ""), out.get(4, ""), out.get(6, "")

class Cast:
    pos = 0.0
    since = None
    duration = 90.0

    @classmethod
    def position(cls):
        p = cls.pos
        if STATE["cast"]["state"] == "PLAYING" and cls.since:
            p += time.time() - cls.since
        return min(p, cls.duration)

def cast_conn(conn):
    lock = threading.Lock()
    c = STATE["cast"]
    def send(src, dst, ns, payload):
        m = pb_msg(src, dst, ns, payload)
        with lock:
            conn.sendall(struct.pack(">I", len(m)) + m)
    def receiver_status(rid):
        apps = [{"appId": "CC1AD845", "displayName": "Default Media Receiver", "sessionId": "sess-1", "transportId": "web-5"}] if c["launched"] else []
        send("receiver-0", "sender-0", "urn:x-cast:com.google.cast.receiver",
             {"type": "RECEIVER_STATUS", "requestId": rid, "status": {"applications": apps, "volume": {"level": (c["volume"] or 50) / 100, "muted": False}}})
    def media_status(rid):
        st = [] if c["state"] == "IDLE" and not c["load"] else [{"mediaSessionId": 1, "playerState": c["state"], "currentTime": Cast.position(),
              "media": {"duration": Cast.duration, "contentId": (c["load"] or {}).get("contentId")}, "volume": {"level": (c["volume"] or 50) / 100}}]
        send("web-5", "sender-0", "urn:x-cast:com.google.cast.media", {"type": "MEDIA_STATUS", "requestId": rid, "status": st})
    try:
        while True:
            head = b""
            while len(head) < 4:
                chunk = conn.recv(4 - len(head))
                if not chunk: return
                head += chunk
            n = struct.unpack(">I", head)[0]
            body = b""
            while len(body) < n:
                chunk = conn.recv(n - len(body))
                if not chunk: return
                body += chunk
            src, dst, ns, payload = pb_read(body)
            p = json.loads(payload) if payload else {}
            t, rid = p.get("type"), p.get("requestId", 0)
            with STATE_LOCK:
                c["types"].append(t)
            if t == "CONNECT": c["connected"] = True
            elif t == "PING": send("receiver-0", src, ns, {"type": "PONG"})
            elif t == "LAUNCH":
                c["launched"] = True; receiver_status(rid)
            elif t == "GET_STATUS" and ns.endswith("receiver"): receiver_status(rid)
            elif t == "SET_VOLUME":
                c["volume"] = round(p["volume"]["level"] * 100); receiver_status(rid)
            elif t == "LOAD":
                c["load"] = p["media"]
                c["state"] = "BUFFERING"
                Cast.pos, Cast.since = float(p.get("currentTime") or 0), None
                threading.Thread(target=fetch, args=(p["media"]["contentId"], "cast"), daemon=True).start()
                c["state"], Cast.since = "PLAYING", time.time()
                media_status(rid)
            elif t == "PAUSE":
                Cast.pos, Cast.since = Cast.position(), None; c["state"] = "PAUSED"; media_status(rid)
            elif t == "PLAY":
                c["state"], Cast.since = "PLAYING", time.time(); media_status(rid)
            elif t == "SEEK":
                Cast.pos = float(p["currentTime"]); c["seek"] = Cast.pos
                if c["state"] == "PLAYING": Cast.since = time.time()
                media_status(rid)
            elif t == "GET_STATUS": media_status(rid)
            elif t == "STOP" and ns.endswith("media"):
                c["state"] = "IDLE"; c["load"] = None; media_status(rid)
            elif t == "STOP":
                c["launched"] = False; c["state"] = "IDLE"; receiver_status(rid)
    except Exception as e:
        print("cast conn:", e, file=sys.stderr)
    finally:
        conn.close()

def cast_server():
    cert, key = os.path.join(HERE, "fakecast-cert.pem"), os.path.join(HERE, "fakecast-key.pem")
    if not os.path.exists(cert):
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", key, "-out", cert,
                        "-days", "3650", "-subj", "/CN=fakecast"], check=True, capture_output=True)
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.load_cert_chain(cert, key)
    s = socket.socket()
    s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    s.bind(("127.0.0.1", 8211))
    s.listen(5)
    while True:
        raw, _ = s.accept()
        try:
            conn = ctx.wrap_socket(raw, server_side=True)
        except Exception as e:
            print("tls:", e, file=sys.stderr); raw.close(); continue
        threading.Thread(target=cast_conn, args=(conn,), daemon=True).start()

if __name__ == "__main__":
    for f in (ssdp, mdns, cast_server):
        threading.Thread(target=f, daemon=True).start()
    print("fake cast devices up: tv http://127.0.0.1:8210/desc.xml, chromecast 127.0.0.1:8211", flush=True)
    ThreadingHTTPServer(("127.0.0.1", 8210), Handler).serve_forever()
