#!/usr/bin/env bash
# A fast resize on Wayland, measured: a nested KWin of its own (own D-Bus session, own XDG folders, nothing of the
# desktop's touched), an app in it at 100,100 sized 1000x640 with the protocol traced, its right edge dragged out
# and back three times in 4 ms steps, the commits counted whose buffer the compositor stretched, and how long each
# size took from the compositor's configure to a frame of it (eng/wayland-resize-lag.py).
#
#   eng/wayland-resize.sh [app command...]        (default: the Release Gallery)
#   VK_DRIVER_FILES=/usr/share/vulkan/icd.d/lvp_icd.x86_64.json WAIT=10 eng/wayland-resize.sh   (lavapipe)
#
# Prints both; the app's log is kept in $OUT (default a temp folder). Needs kwin_wayland,
# dbus-run-session and python3. An app with a frame of its own draws a 78 px shadow margin, so the right edge of a
# 1000 px window at x=100 is grabbed at 1103.
set -u
here=$(cd "$(dirname "$0")" && pwd)
[ $# -gt 0 ] || set -- dotnet "$here/../samples/Gallery/bin/Release/net10.0/Gallery.dll"
OUT=${OUT:-$(mktemp -d)}
if [ -z "${GPUCS_IN_DBUS:-}" ]; then
    # A bus of its own with no service folders: nothing is activated, as the session bus's activation goes through
    # systemd --user and started a portal and a secret service on the real desktop each run.
    mkdir -p "$OUT"
    cat > "$OUT/bus.conf" <<'BUS'
<busconfig>
  <type>session</type>
  <listen>unix:tmpdir=/tmp</listen>
  <auth>EXTERNAL</auth>
  <policy context="default"><allow send_destination="*" eavesdrop="true"/><allow eavesdrop="true"/><allow own="*"/></policy>
</busconfig>
BUS
    GPUCS_IN_DBUS=1 OUT=$OUT timeout 120 dbus-run-session --config-file="$OUT/bus.conf" -- "$0" "$@" > "$OUT/result.txt" 2>/dev/null < /dev/null
    cat "$OUT/result.txt"
    exit 0
fi
export XDG_CONFIG_HOME=$OUT/config XDG_DATA_HOME=$OUT/data XDG_CACHE_HOME=$OUT/cache XDG_STATE_HOME=$OUT/state
mkdir -p "$XDG_CONFIG_HOME" "$XDG_DATA_HOME" "$XDG_CACHE_HOME" "$XDG_STATE_HOME"
cat > "$XDG_CONFIG_HOME/kwinrulesrc" <<'RULES'
[1]
Description=gpu-cs app
position=100,100
positionrule=2
size=1000,640
sizerule=3
wmclass=gpucs-resize
wmclassmatch=1

[General]
Order=1
RULES
sock=gpucs-resize-$$
kwin_wayland --virtual --width 1600 --height 1000 --socket "$sock" --no-lockscreen --no-global-shortcuts > "$OUT/kwin.log" 2>&1 &
kw=$!
for _ in $(seq 100); do [ -S "$XDG_RUNTIME_DIR/$sock" ] && break; sleep 0.05; done
export WAYLAND_DISPLAY=$sock
( SDL_VIDEODRIVER=wayland SDL_APP_ID=gpucs-resize WAYLAND_DEBUG=client exec "$@" > "$OUT/app.out" 2> "$OUT/app.log" ) &
app=$!
sleep "${WAIT:-6}"
python3 "$here/kwin-fake-input.py" "move 600 400" click "sleep 0.5" "move 1103 400" "sleep 0.2" down \
    "drag 1103 400 1503 400 20 4" "drag 1503 400 1103 400 20 4" "drag 1103 400 1503 400 20 4" "drag 1503 400 1203 400 10 4" \
    "sleep 0.6" up
sleep 1
kill $app 2>/dev/null; sleep 0.3; kill $kw 2>/dev/null; wait
python3 "$here/wayland-stretch.py" "$OUT/app.log"
python3 "$here/wayland-resize-lag.py" "$OUT/app.log"
