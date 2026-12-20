# Pages for the web view's run, served on 127.0.0.1 only: a page with words to find and an icon, one that downloads
# a file as it opens, and one behind a sign-in. Each request is logged to the file given.
import struct
import sys
import zlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PORT = int(sys.argv[1])
LOG = open(sys.argv[2], "a", buffering=1)


def png(size, rgb):
    row = b"\x00" + bytes(rgb) * size
    raw = row * size

    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))

    header = struct.pack(">IIBBBBB", size, size, 8, 2, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b"")


INDEX = b"""<!doctype html><html><head><meta charset="utf-8"><title>Local test page</title>
<link rel="icon" href="/icon.png">
<style>body { font: 16px system-ui; margin: 24px; } p { max-width: 40em; }
#pad { position: fixed; top: 8px; right: 8px; padding: 8px 12px; border: 2px solid #888; background: #eee; }
#pad:hover { background: #fc0; border-color: #c60; }</style></head><body>
<h2>A page served from 127.0.0.1</h2>
<p>A needle in the first line, a second needle here, and the third needle at the end.</p>
<p><a href="/file.csv">A file to download</a> &middot; <a href="/auth">A page behind a sign-in</a></p>
<p><input id="field" placeholder="A field to type in"></p>
<p id="where"></p>
<div id="pad">Pointer: <span id="moves">0</span> moves, <span id="clicks">0</span> clicks, <span id="wheels">0</span> wheels</div>
<script>
  document.getElementById('where').textContent = 'Opened at ' + location.href;
  const pad = document.getElementById('pad');
  for (const [kind, id] of [['mousemove', 'moves'], ['click', 'clicks'], ['wheel', 'wheels']]) {
    pad.addEventListener(kind, () => { const n = document.getElementById(id); n.textContent = +n.textContent + 1; });
  }
  if (location.search === '?download') setTimeout(() => { location.href = '/file.csv'; }, 300);
</script>
</body></html>"""

ICON = png(16, (220, 40, 60))


class Pages(BaseHTTPRequestHandler):
    def log_message(self, format, *args):
        LOG.write("%s %s\n" % (self.address_string(), format % args))

    def send(self, status, kind, body, headers=()):
        self.send_response(status)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(body)))
        for name, value in headers:
            self.send_header(name, value)
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        path = self.path.split("?")[0]
        if path in ("/", "/index.html"):
            self.send(200, "text/html; charset=utf-8", INDEX)
        elif path in ("/icon.png", "/favicon.ico"):
            self.send(200, "image/png", ICON)
        elif path == "/file.csv":
            body = b"name,count\n" + b"".join(b"row %d,%d\n" % (i, i) for i in range(2000))
            self.send(200, "text/csv", body, [("Content-Disposition", 'attachment; filename="file.csv"')])
        elif path == "/auth":
            if self.headers.get("Authorization"):
                self.send(200, "text/html", b"<title>Signed in</title><h2>Signed in</h2>")
            else:
                self.send(401, "text/html", b"<title>Sign in needed</title><h2>401: sign in needed</h2>",
                          [("WWW-Authenticate", 'Basic realm="gpu-cs test"')])
        else:
            self.send(404, "text/plain", b"not found")


ThreadingHTTPServer(("127.0.0.1", PORT), Pages).serve_forever()
