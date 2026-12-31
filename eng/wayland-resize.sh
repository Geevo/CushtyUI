#!/usr/bin/env bash
# A fast resize on Wayland, measured: a nested KWin of its own (own D-Bus session, own XDG folders, nothing of the
# desktop's touched), an app in it at 100,100 sized 1000x640 with the protocol traced, its right edge dragged out
# and back three times in 4 ms steps, the commits counted whose buffer the compositor stretched, and how long each
# size took from the compositor's configure to a frame of it, the commits whose buffer doesn't fit the window geometry
# they carry (all three read from the trace by eng/wayland-trace.cs), and where KWin put the window's top-left, read
# from KWin itself by a script (eng/kwin-geometry.js), which a right-edge drag should leave where it is.
#
#   eng/wayland-resize.sh [app command...]        (default: the Release Gallery)
#   VK_DRIVER_FILES=/usr/share/vulkan/icd.d/lvp_icd.x86_64.json WAIT=10 eng/wayland-resize.sh   (lavapipe)
#   ACTION=maximize eng/wayland-resize.sh         (the title bar double-clicked: maximize, restore, twice)
#   ACTION=min eng/wayland-resize.sh              (the right edge dragged in past the minimum width and back)
#   ACTION=open eng/wayland-resize.sh             (no input: waits for the app to end by itself, at most WAIT seconds,
#                                                  and prints its exit code and the windows drawn to too early)
#   ACTION=minimise STRESS_RENDERS=9 eng/wayland-resize.sh dotnet samples/Stress/bin/Release/net10.0/Stress.dll
#                                                 (minimised for 3 s and shown again; prints the renders each second had)
#   XWAYLAND=1 ACTION=minimise ...                (the same with the app on X11)
#
# Prints all of it; the app's log is kept in $OUT (default a temp folder). Needs kwin_wayland,
# dbus-run-session and dotnet. The right edge of a 1000 px window at x=100 is grabbed at 1103, in the shadow
# an app with a frame of its own draws round it.
set -u
here=$(cd "$(dirname "$0")" && pwd)
[ $# -gt 0 ] || set -- dotnet "$here/../samples/Gallery/bin/Release/net10.0/Gallery.dll"
OUT=${OUT:-$(mktemp -d)}
if [ -z "${CUSHTY_IN_DBUS:-}" ]; then
    # A bus of its own with no service folders: nothing is activated, as the session bus's activation goes through
    # systemd --user and started a portal and a secret service on the real desktop each run.
    mkdir -p "$OUT"
    # The scripts are built here, where dotnet has its own folders and time, and no build server is left behind.
    tools="kwin-fake-input wayland-trace"
    [ "${ACTION:-drag}" = minimise ] && tools="" # neither input nor a trace
    for tool in $tools; do
        dotnet build "$here/$tool.cs" -o "$OUT/tools" --disable-build-servers -v:q --nologo > "$OUT/$tool.build" 2>&1 ||
            { cat "$OUT/$tool.build"; exit 1; }
    done
    cat > "$OUT/bus.conf" <<'BUS'
<busconfig>
  <type>session</type>
  <listen>unix:tmpdir=/tmp</listen>
  <auth>EXTERNAL</auth>
  <policy context="default"><allow send_destination="*" eavesdrop="true"/><allow eavesdrop="true"/><allow own="*"/></policy>
</busconfig>
BUS
    CUSHTY_IN_DBUS=1 OUT=$OUT timeout 120 dbus-run-session --config-file="$OUT/bus.conf" -- "$0" "$@" > "$OUT/result.txt" 2>/dev/null < /dev/null
    cat "$OUT/result.txt"
    exit 0
fi
input() { dotnet "$OUT/tools/kwin-fake-input.dll" "$@"; }
trace() { dotnet "$OUT/tools/wayland-trace.dll" "$@"; }
export XDG_CONFIG_HOME=$OUT/config XDG_DATA_HOME=$OUT/data XDG_CACHE_HOME=$OUT/cache XDG_STATE_HOME=$OUT/state
mkdir -p "$XDG_CONFIG_HOME" "$XDG_DATA_HOME" "$XDG_CACHE_HOME" "$XDG_STATE_HOME"
cat > "$XDG_CONFIG_HOME/kwinrulesrc" <<'RULES'
[1]
Description=CushtyUI app
position=100,100
positionrule=2
size=1000,640
sizerule=3
wmclassmatch=0

[General]
Order=1
RULES
sock=cushtyui-resize-$$
session=()
if [ -n "${XWAYLAND:-}" ]; then
    # Started by KWin with its X server's address, which it hands on: the app runs from here, as the others do.
    printf '#!/bin/sh\necho "export DISPLAY=$DISPLAY XAUTHORITY=$XAUTHORITY" > "%s/x11"\nmv "%s/x11" "%s/x11.env"\n' \
        "$OUT" "$OUT" "$OUT" > "$OUT/x11.sh"
    chmod +x "$OUT/x11.sh"
    session=(--xwayland "$OUT/x11.sh")
fi
QT_FORCE_STDERR_LOGGING=1 QT_LOGGING_RULES="js=true" kwin_wayland --virtual --width 1600 --height 1000 --socket "$sock" --no-lockscreen --no-global-shortcuts "${session[@]}" > "$OUT/kwin.log" 2>&1 &
kw=$!
for _ in $(seq 100); do [ -S "$XDG_RUNTIME_DIR/$sock" ] && break; sleep 0.05; done
export WAYLAND_DISPLAY=$sock
if [ -n "${XWAYLAND:-}" ]; then
    for _ in $(seq 100); do [ -f "$OUT/x11.env" ] && break; sleep 0.1; done
    . "$OUT/x11.env"
    export CUSHTY_PLATFORM=x11
fi
( SDL_VIDEODRIVER=wayland SDL_APP_ID=cushtyui-resize WAYLAND_DEBUG=client exec "$@" > "$OUT/app.out" 2> "$OUT/app.log" ) &
app=$!
if [ "${ACTION:-drag}" = open ]; then
    ( sleep "${WAIT:-6}"; kill $app ) 2>/dev/null &
    late=$!
    wait $app
    echo "the app ended with $?"
    grep "^web view" "$OUT/app.out" # STRESS_WEB=1
    kill $late $kw 2>/dev/null
    trace first-frame "$OUT/app.log"
    exit 0
fi
minimise() {
    id=$(dbus-send --session --print-reply --dest=org.kde.KWin /Scripting org.kde.kwin.Scripting.loadScript \
        string:"$here/kwin-minimise.js" string:"cushtyui-minimise-$1" 2>>"$OUT/script.err" | awk '/int32/ {print $2}')
    [ -n "$id" ] && dbus-send --session --print-reply --dest=org.kde.KWin "/Scripting/Script$id" \
        org.kde.kwin.Script.run > /dev/null 2>>"$OUT/script.err"
}
if [ "${ACTION:-drag}" = minimise ]; then
    for _ in $(seq 100); do grep -q "^second 2:" "$OUT/app.out" && break; sleep 0.1; done
    minimise 1
    sleep 3
    minimise 2
    wait $app
    kill $kw 2>/dev/null
    grep -E "^second|^  animation" "$OUT/app.out"
    exit 0
fi
sleep "${WAIT:-6}"
# Where KWin puts the window, from a script of its own (eng/kwin-geometry.js), to $OUT/kwin.log.
id=$(dbus-send --session --print-reply --dest=org.kde.KWin /Scripting org.kde.kwin.Scripting.loadScript \
    string:"$here/kwin-geometry.js" string:cushtyui-geometry 2>"$OUT/script.err" | awk '/int32/ {print $2}')
[ -n "$id" ] && dbus-send --session --print-reply --dest=org.kde.KWin /Scripting org.kde.kwin.Scripting.start > /dev/null 2>>"$OUT/script.err"
sleep 0.3
if [ "${ACTION:-drag}" = maximize ]; then
    # The title bar double-clicked to maximize and again to restore, twice.
    dbl=("down" "up" "sleep 0.08" "down" "up")
    input "move 600 400" click "sleep 0.5" "move 600 112" "${dbl[@]}" "sleep 1" \
        "move 600 12" "${dbl[@]}" "sleep 1" "move 600 112" "${dbl[@]}" "sleep 1" "move 600 12" "${dbl[@]}" "sleep 1"
elif [ "${ACTION:-drag}" = min ]; then
    # The right edge dragged out and then in past the window's minimum width, back and forth near it.
    input "move 600 400" click "sleep 0.5" "move 1103 400" "sleep 0.2" down \
        "drag 1103 400 1303 400 10 4" "drag 1303 400 803 400 25 4" "drag 803 400 1153 400 15 4" \
        "drag 1153 400 853 400 15 4" "drag 853 400 1123 400 15 4" "drag 1123 400 903 400 10 4" "drag 903 400 853 400 5 30" "sleep 0.6" up
else
    input "move 600 400" click "sleep 0.5" "move 1103 400" "sleep 0.2" down \
        "drag 1103 400 1503 400 20 4" "drag 1503 400 1103 400 20 4" "drag 1103 400 1503 400 20 4" \
        "drag 1503 400 1203 400 10 4" "sleep 0.6" up
fi
sleep 1
kill $app 2>/dev/null; sleep 0.3; kill $kw 2>/dev/null; wait
trace resize "$OUT/app.log"
# Where KWin put the window's top-left on each change, from eng/kwin-geometry.js: a right-edge drag should leave it.
grep -o 'cushtyui-geometry [0-9]* [a-z]* frame [-0-9]*,[-0-9]*' "$OUT/kwin.log" | awk '{print $5}' | sort | uniq -c |
    awk '{n++; s = s " " $2 " (" $1 ")"} END {print "KWin placed the window at " n + 0 " positions:" s}'
# The window's last size, which a drag past the minimum width (ACTION=min) should leave at the minimum.
grep -o 'cushtyui-geometry [0-9]* [a-z]* frame [-0-9]*,[-0-9]* [0-9]*x[0-9]*' "$OUT/kwin.log" | tail -1 |
    awk '{print "KWin left the window at " $6}'
