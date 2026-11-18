#!/usr/bin/env python3
# Reads a WAYLAND_DEBUG=client log of a window being resized and says how long each size took to reach the screen:
# from the compositor's configure to the first commit of a buffer that size. A configure overtaken by a later one
# before a frame of its size was committed isn't counted. A frame of our own adds its shadow margin to the buffer.
#
#   eng/wayland-resize-lag.py app.log [margin=78]   ->   "11 sizes: median 24.1 ms, worst 31.0 ms"
import re, sys
margin = int(sys.argv[2]) if len(sys.argv) > 2 else 78
def t(line):
    m = re.match(r"\[(\d+):(\d+):([\d.]+)\]", line)
    return (int(m.group(1)) * 60 + int(m.group(2))) * 60 + float(m.group(3)) if m else None
sizes, buf, waiting, lags, started = {}, None, [], [], False  # the window's first size, before it shows, not counted
for line in open(sys.argv[1], errors="replace"):
    m = re.search(r"xdg_toplevel#\d+\.configure\((\d+), (\d+),", line)
    if m and "->" not in line and int(m.group(1)) > 0 and started:
        waiting.append((t(line), int(m.group(1)) + 2 * margin, int(m.group(2)) + 2 * margin))
    m = re.search(r"create_immed\(new id wl_buffer#(\d+), (\d+), (\d+)", line) or \
        re.search(r"create_buffer\(new id wl_buffer#(\d+), -?\d+, (\d+), (\d+)", line)
    if m: sizes[m.group(1)] = (int(m.group(2)), int(m.group(3)))
    m = re.search(r"-> wl_surface#3\.attach\(wl_buffer#(\d+)", line)
    if m: buf = m.group(1)
    if "-> wl_surface#3.commit()" in line and buf in sizes: started = True
    if "-> wl_surface#3.commit()" in line and buf in sizes and waiting:
        size = sizes[buf]
        for i, (t0, w, h) in enumerate(waiting):
            if (w, h) == size:
                lags.append((t(line) - t0) * 1000)
                waiting = waiting[i + 1:]
                break
lags = [x for x in lags if x < 500]  # a size the drag came back to long after
print(" ".join(f"{x:.0f}" for x in lags)) if "-v" in sys.argv else None
lags.sort()
if lags: print(f"{len(lags)} sizes: median {lags[len(lags) // 2]:.1f} ms, worst {lags[-1]:.1f} ms")
else: print("no sizes reached the screen")
