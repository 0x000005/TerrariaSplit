#!/bin/bash
# Launch only on a new, private X server. The system's display never receives test input.
set -euo pipefail
root=$(cd "$(dirname "$0")/../.." && pwd)
cd "$root"
app=$(realpath "${1:?usage: verify.sh /path/to/TerrariaSplit.Desktop}")
test -x "$app"
mkdir -p test/Temp
work=$(mktemp -d "$root/test/Temp/desktop-session-XXXXXX")
exec env -u WAYLAND_DISPLAY -u DBUS_SESSION_BUS_ADDRESS XDG_SESSION_TYPE=x11 \
    XDG_DATA_HOME="$work/data" XDG_CONFIG_HOME="$work/config" XDG_CACHE_HOME="$work/cache" \
    xvfb-run -a -s '-screen 0 1920x1080x24 -nolisten tcp' bash -seu -- "$app" "$work" <<'SESSION'
app=$1
work=$2
echo "Session: $work"
openbox >"$work/openbox.log" 2>&1 &
wm=$!
sleep 0.5
"$app" >"$work/desktop.log" 2>&1 &
pid=$!
cleanup() {
    if kill -0 "$pid" 2>/dev/null; then kill "$pid" 2>/dev/null || true; fi
    kill "$wm" 2>/dev/null || true
    head -15 "$work/desktop.log"
}
trap cleanup EXIT
window=$(timeout 25 xdotool search --sync --all --onlyvisible --pid "$pid" --name '^TerrariaSplit$' | head -1)
test -n "$window"
sleep 1
xdotool windowactivate --sync "$window"
xdotool getwindowgeometry "$window"
measure() {
    local ticks hz start end rss
    hz=$(getconf CLK_TCK)
    start=$(awk '{print $14+$15}' /proc/"$pid"/stat)
    sleep 10
    end=$(awk '{print $14+$15}' /proc/"$pid"/stat)
    rss=$(awk '/^VmRSS:/ {print $2}' /proc/"$pid"/status)
    ticks=$((end-start))
    awk -v ticks="$ticks" -v hz="$hz" -v rss="$rss" 'BEGIN {printf "idleCpuPercentOneCore=%.2f rssMiB=%.2f\n",ticks*10/hz,rss/1024}'
}
measure
xdotool key F9
sleep 0.3
xdotool key F9
sleep 0.3
xdotool mousemove --window "$window" 30 30 click 3
sleep 0.5
xwininfo -root -tree >"$work/after-right-click.log"
xdotool key --delay 100 Down Down Down Return
settings=$(timeout 8 xdotool search --sync --onlyvisible --all --pid "$pid" --name '^TerrariaSplit (Settings|设置)$' | head -1) || true
if [[ -z "$settings" ]]; then
    echo "Right-click did not open a usable menu with Settings." >&2
    xwininfo -root -tree | grep TerrariaSplit || true
    exit 1
fi
echo "Opened Settings from the overlay context menu."
xdotool windowactivate --sync "$settings"
sleep 0.5
# Exercise the compact General page on the actual desktop. Check that a focused
# closed language dropdown leaves scrolling to the page instead of changing locale.
original_title=$(xdotool getwindowname "$settings")
xdotool mousemove --window "$settings" 960 64 click 1
xdotool key Escape
xdotool click 5
sleep 0.15
test "$(xdotool getwindowname "$settings")" = "$original_title"
xdotool mousemove --window "$settings" 960 235 click 1
xdotool key --delay 70 ctrl+k
xdotool mousemove --window "$settings" 1064 677 click 1
profile="$XDG_DATA_HOME/TerrariaSplit/Settings/settings.json"
for n in $(seq 1 50); do
    if grep -Eq '"PauseResumeKey":[[:space:]]*"K, Control"' "$profile"; then break; fi
    sleep 0.1
done
grep -E '"PauseResumeKey":[[:space:]]*"K, Control"' "$profile"
echo "Captured and saved Ctrl+K using a real pointer click."
sleep 0.3
xdotool windowactivate --sync "$window"
xdotool key alt+F4
for n in $(seq 1 80); do
    if ! kill -0 "$pid" 2>/dev/null; then break; fi
    sleep 0.1
done
if kill -0 "$pid" 2>/dev/null; then echo 'Desktop failed to exit normally.' >&2; exit 1; fi
wait "$pid"
test -d "$XDG_DATA_HOME/TerrariaSplit/Settings"
echo 'Desktop launch, input sequence and normal shutdown completed.'
SESSION
