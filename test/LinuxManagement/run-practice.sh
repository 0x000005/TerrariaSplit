#!/bin/sh
set -eu
if [ "${TERRARIA_SPLIT_PRACTICE_XVFB:-}" != "1" ]; then
    exec env -u WAYLAND_DISPLAY -u DBUS_SESSION_BUS_ADDRESS TERRARIA_SPLIT_PRACTICE_XVFB=1 XDG_SESSION_TYPE=x11 \
        xvfb-run -a -s '-screen 0 1280x800x24 -nolisten tcp' sh "$0" "$@"
fi
openbox &
wm=$!
trap 'kill "$wm" 2>/dev/null || true' EXIT
for attempt in $(seq 1 50); do
    if xprop -root _NET_SUPPORTING_WM_CHECK | grep -q 'window id'; then break; fi
    kill -0 "$wm"
    sleep 0.1
done
xprop -root _NET_SUPPORTING_WM_CHECK | grep 'window id'
TERRARIA_SPLIT_ISOLATED_X11=1 .build/publish/TerrariaSplit.Linux.Management.Smoke/release_linux-x64/TerrariaSplit.Linux.Management.Smoke "${1:---practice-x11}"
