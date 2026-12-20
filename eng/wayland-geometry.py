#!/usr/bin/env python3
# Reads a WAYLAND_DEBUG=client log and counts the commits of the window's surface whose buffer doesn't fit the
# window geometry (xdg_surface.set_window_geometry) and viewport they carry: a frame drawn with one shadow margin or
# size placed by another, which jumps the window's content sideways for a frame as it is maximized or restored, or
# stretched by the viewport. At a compositor scale of 1, as a nested KWin is, buffer pixels and logical px agree.
#
#   eng/wayland-geometry.py app.log [-v]   ->   "N commits with a buffer, M misplaced" and examples
import re, sys
surf = xdg = vp = None
sizes, geo, dest, buf = {}, None, None, None
commits = bad = 0; examples = []; verbose = "-v" in sys.argv
for line in open(sys.argv[1], errors="replace"):
    m = re.search(r"get_xdg_surface\(new id (?:xdg_surface|\[unknown\])#(\d+), wl_surface#(\d+)\)", line)
    if m and xdg is None: xdg, surf = m.group(1), m.group(2)
    m = re.search(r"get_viewport\(new id (?:wp_viewport|\[unknown\])#(\d+), wl_surface#(\d+)\)", line)
    if m and vp is None: vp = m.group(1)
    m = re.search(r"create_immed\(new id wl_buffer#(\d+), (\d+), (\d+)", line) or \
        re.search(r"create_buffer\(new id wl_buffer#(\d+), -?\d+, (\d+), (\d+)", line)
    if m: sizes[m.group(1)] = (int(m.group(2)), int(m.group(3)))
    if xdg and f"-> xdg_surface#{xdg}.set_window_geometry(" in line:
        g = re.search(r"set_window_geometry\((-?\d+), (-?\d+), (-?\d+), (-?\d+)\)", line); geo = tuple(map(int, g.groups()))
    if vp and f"-> wp_viewport#{vp}.set_destination(" in line:
        d = re.search(r"set_destination\((-?\d+), (-?\d+)\)", line); dest = (int(d.group(1)), int(d.group(2)))
    if surf and f"-> wl_surface#{surf}.attach(" in line:
        buf = re.search(r"attach\((?:wl_buffer#(\d+)|nil)", line).group(1)
    if surf and f"-> wl_surface#{surf}.commit()" in line and buf and geo:
        size = sizes.get(buf)
        if not size: continue
        commits += 1
        shown = dest if dest and dest[0] > 0 else size
        want = (geo[2] + 2 * geo[0], geo[3] + 2 * geo[1])
        ok = shown == size and size == want
        if verbose: print(f"{line[1:16]} buffer {size[0]}x{size[1]} shown {shown[0]}x{shown[1]} geometry {geo}{'' if ok else '  <-- wrong'}")
        if not ok:
            bad += 1
            if len(examples) < 8: examples.append(f"{line[1:16]} buffer {size[0]}x{size[1]} shown at {shown[0]}x{shown[1]} with geometry {geo}")
print(f"{commits} commits with a buffer, {bad} misplaced or stretched")
for e in examples: print("  " + e)
