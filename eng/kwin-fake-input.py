#!/usr/bin/env python3
# Real pointer and keyboard input for a nested KWin, through org_kde_kwin_fake_input, which KWin offers to any
# client with no prompt. Speaks the Wayland wire protocol itself, so it needs nothing installed.
#
#   WAYLAND_DISPLAY=<nested socket> eng/kwin-fake-input.py "move 620 354" click "key 29 1" "sleep 0.2" ...
#
# move x y: absolute, in the compositor's logical pixels. click: the left button down and up; down and up, each alone;
# middle: the middle button down and up.
# drag x0 y0 x1 y1 steps ms: moves in that many steps, ms apart (with the button held, a drag). key code state: a
# Linux key code (29 left Ctrl, 42 left Shift) pressed (1) or released (0). Run the nested KWin with its own
# XDG_CONFIG_HOME and D-Bus session, or it writes into your real KWin config.
import os, socket, struct, sys, time
sock = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
sock.connect(os.path.join(os.environ["XDG_RUNTIME_DIR"], os.environ["WAYLAND_DISPLAY"]))
nid = [2]
def new():
    n = nid[0]; nid[0] += 1; return n
def s(x):
    b = x.encode() + b"\0"; return struct.pack("<I", len(b)) + b + b"\0" * ((4 - len(b) % 4) % 4)
def send(obj, op, payload=b""):
    sock.sendall(struct.pack("<II", obj, (8 + len(payload)) << 16 | op) + payload)
buf = b""
def events():
    global buf
    while True:
        while len(buf) >= 8:
            obj, so = struct.unpack("<II", buf[:8]); size = so >> 16
            if len(buf) < size: break
            yield obj, so & 0xffff, buf[8:size]; buf = buf[size:]
        buf += sock.recv(65536)
def sync():
    cb = new(); send(1, 0, struct.pack("<I", cb))
    for obj, op, p in events():
        if obj == cb: return
reg = new(); send(1, 1, struct.pack("<I", reg))
cb = new(); send(1, 0, struct.pack("<I", cb))
fake = None
for obj, op, p in events():
    if obj == reg and op == 0:
        name, = struct.unpack("<I", p[:4]); ln, = struct.unpack("<I", p[4:8]); iface = p[8:8 + ln - 1].decode()
        ver, = struct.unpack("<I", p[8 + (ln + 3) // 4 * 4:][:4])
        if iface == "org_kde_kwin_fake_input":
            fake = new(); send(reg, 0, struct.pack("<I", name) + s(iface) + struct.pack("<I", min(ver, 4)) + struct.pack("<I", fake))
    if obj == cb: break
assert fake, "no fake input"
send(fake, 0, s("probe") + s("test"))
fx = lambda v: struct.pack("<i", int(v * 256))
for cmd in sys.argv[1:]:
    a = cmd.split()
    if a[0] == "move": send(fake, 9, fx(float(a[1])) + fx(float(a[2])))
    elif a[0] == "click":
        send(fake, 2, struct.pack("<II", 0x110, 1)); sync(); time.sleep(0.05)
        send(fake, 2, struct.pack("<II", 0x110, 0))
    elif a[0] == "middle":
        send(fake, 2, struct.pack("<II", 0x112, 1)); sync(); time.sleep(0.05)
        send(fake, 2, struct.pack("<II", 0x112, 0))
    elif a[0] == "down": send(fake, 2, struct.pack("<II", 0x110, 1))
    elif a[0] == "up": send(fake, 2, struct.pack("<II", 0x110, 0))
    elif a[0] == "drag":
        x0, y0, x1, y1, steps, ms = map(float, a[1:7])
        for i in range(1, int(steps) + 1):
            t = i / steps
            send(fake, 9, fx(x0 + (x1 - x0) * t) + fx(y0 + (y1 - y0) * t)); time.sleep(ms / 1000)
    elif a[0] == "key": send(fake, 10, struct.pack("<II", int(a[1]), int(a[2])))
    elif a[0] == "sleep": time.sleep(float(a[1]))
    sync(); time.sleep(0.001)
