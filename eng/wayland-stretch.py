#!/usr/bin/env python3
# Reads a WAYLAND_DEBUG=client log and counts the commits of the window's surface whose buffer isn't the size its
# wp_viewport shows it at: frames the compositor stretched or squashed. At a compositor scale of 1, as a nested
# KWin is, a buffer's pixels and the viewport's logical size are the same numbers.
#
#   eng/wayland-stretch.py app.log   ->   "18 commits with a buffer, 0 stretched (0%)" and up to 8 examples
import re, sys
surf = vp = None
sizes, dest, buf = {}, None, None
commits = stretched = 0; examples = []
for line in open(sys.argv[1], errors="replace"):
    m = re.search(r"get_viewport\(new id (?:wp_viewport|\[unknown\])#(\d+), wl_surface#(\d+)\)", line)
    if m and surf is None: vp, surf = m.group(1), m.group(2)
    m = re.search(r"create_immed\(new id wl_buffer#(\d+), (\d+), (\d+)", line) or \
        re.search(r"create_buffer\(new id wl_buffer#(\d+), -?\d+, (\d+), (\d+)", line)
    if m: sizes[m.group(1)] = (int(m.group(2)), int(m.group(3)))
    if vp and f"wp_viewport#{vp}.set_destination(" in line:
        d = re.search(r"set_destination\((-?\d+), (-?\d+)\)", line); dest = (int(d.group(1)), int(d.group(2)))
    if surf and f"wl_surface#{surf}.attach(" in line:
        buf = re.search(r"attach\((?:wl_buffer#(\d+)|nil)", line).group(1)
    if surf and f"-> wl_surface#{surf}.commit()" in line and buf and dest and dest[0] > 0:
        commits += 1
        size = sizes.get(buf)
        if size and size != dest:
            stretched += 1
            if len(examples) < 8: examples.append(f"{line[1:16]} buffer {size[0]}x{size[1]} shown at {dest[0]}x{dest[1]}")
print(f"{commits} commits with a buffer, {stretched} stretched ({100 * stretched / max(commits, 1):.0f}%)")
for e in examples: print("  " + e)
