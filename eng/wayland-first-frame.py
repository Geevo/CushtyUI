#!/usr/bin/env python3
# From a WAYLAND_DEBUG=client log: how many windows the compositor configured, and how many were given a buffer
# before it had. One committed between get_xdg_surface and the first configure is a protocol error (xdg_surface
# error 3) that ends the app's connection; one before that is a frame nobody sees, a moment from being such an error.
import re
import sys

ATTACHED = re.compile(r"-> .*?(wl_surface#\d+)\.attach\(wl_buffer#")
# gpu-cs's own Wayland window names no interface for its new ids, so the trace shows them as [unknown]#N.
MADE = re.compile(r"-> .*get_xdg_surface\(new id (?:xdg_surface|\[unknown\])#(\d+), (wl_surface#\d+)\)")
ACKED = re.compile(r"-> .*?(xdg_surface#\d+)\.ack_configure")
ENDED = re.compile(r"(xdg_\w+|wl_\w+)#\d+: error ")

toplevels = {}
configured = set()
early = set()
ended = False
for line in open(sys.argv[1], errors="replace"):
    if found := ATTACHED.search(line):
        if found[1] not in configured:
            early.add(found[1])
    elif found := MADE.search(line):
        toplevels["xdg_surface#" + found[1]] = found[2]
    elif (found := ACKED.search(line)) and found[1] in toplevels:
        configured.add(toplevels[found[1]])
    elif ENDED.match(line):
        ended = True

early &= set(toplevels.values())
print(f"{len(configured)} windows configured, {len(early)} drawn to before it")
if ended:
    print("the compositor ended the app's connection")
