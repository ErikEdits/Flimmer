"""Test tool for Flimmer Werkzeuge: a small web interface with absolute links, fetch() and a WebSocket echo."""
import base64
import hashlib
import http.server
import socketserver
import struct
import sys

PAGE = """<!doctype html><html><head><title>Werkzeug-Web</title><link rel="stylesheet" href="/style.css"></head>
<body><h1>Werkzeug-Weboberflaeche</h1><img src="/pic.svg" width="40"><p id="api">...</p><p id="ws">...</p><a href="/redirect">weiter</a>
<script>
fetch('/api/hallo').then(function (r) { return r.text(); }).then(function (t) { document.getElementById('api').textContent = t; });
var s = new WebSocket((location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + '/ws');
s.onopen = function () { s.send('ping'); };
s.onmessage = function (e) { document.getElementById('ws').textContent = e.data; };
</script></body></html>"""
SVG = '<svg xmlns="http://www.w3.org/2000/svg" width="40" height="40"><circle cx="20" cy="20" r="18" fill="#a85cff"/></svg>'


class Handler(http.server.BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    def send(self, code, body, ctype, extra=None):
        data = body.encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("X-Frame-Options", "DENY")
        for k, v in (extra or {}).items():
            self.send_header(k, v)
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        if self.path == "/":
            self.send(200, PAGE, "text/html; charset=utf-8", {"Set-Cookie": "werkzeug=1; Path=/"})
        elif self.path == "/style.css":
            self.send(200, "body{background:#202030 url(/pic.svg) no-repeat right top;color:#eee;font-family:sans-serif}", "text/css")
        elif self.path == "/pic.svg":
            self.send(200, SVG, "image/svg+xml")
        elif self.path.startswith("/api/hallo"):
            self.send(200, "Hallo vom Werkzeug", "text/plain; charset=utf-8")
        elif self.path == "/redirect":
            self.send(302, "", "text/plain", {"Location": "/api/hallo"})
        elif self.path == "/ws" and self.headers.get("Upgrade", "").lower() == "websocket":
            self.websocket()
        else:
            self.send(404, "nicht gefunden: " + self.path, "text/plain")

    def websocket(self):
        key = self.headers["Sec-WebSocket-Key"]
        accept = base64.b64encode(hashlib.sha1((key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").encode()).digest()).decode()
        self.send_response(101)
        self.send_header("Upgrade", "websocket")
        self.send_header("Connection", "Upgrade")
        self.send_header("Sec-WebSocket-Accept", accept)
        self.end_headers()
        self.wfile.flush()
        sock = self.connection
        while True:
            head = sock.recv(2)
            if len(head) < 2:
                return
            op, ln = head[0] & 0x0F, head[1] & 0x7F
            if ln == 126:
                ln = struct.unpack(">H", sock.recv(2))[0]
            mask = sock.recv(4) if head[1] & 0x80 else b"\0\0\0\0"
            payload = b""
            while len(payload) < ln:
                payload += sock.recv(ln - len(payload))
            payload = bytes(b ^ mask[i % 4] for i, b in enumerate(payload))
            if op == 8:
                sock.sendall(b"\x88\x00")
                return
            reply = ("echo: " + payload.decode()).encode()
            sock.sendall(bytes([0x81, len(reply)]) + reply)

    def log_message(self, fmt, *args):
        print("web:", fmt % args, flush=True)


class Server(socketserver.ThreadingMixIn, http.server.HTTPServer):
    daemon_threads = True


srv = Server(("127.0.0.1", 0), Handler)
print("Weboberflaeche laeuft auf Port", srv.server_address[1], flush=True)
srv.serve_forever()
