#!/bin/sh
set -eu
task_root=$(pwd)
mkdir -p "$task_root/test/Temp/LinuxForeground"
unset WAYLAND_DISPLAY
export XDG_SESSION_TYPE=x11
geometry=1024x768
if [ "${1:-}" = "--wide-desktop" ]; then geometry=5280x2160; fi
exec xvfb-run --auto-servernum --server-num=148 --error-file="$task_root/test/Temp/LinuxForeground/xvfb.log" \
    --server-args="-screen 0 ${geometry}x24 -nolisten tcp" \
    env TERRARIA_SPLIT_ISOLATED_X11=1 "$task_root/.build/publish/TerrariaSplit.Linux.Foreground.Smoke/release_linux-x64/TerrariaSplit.Linux.Foreground.Smoke" "$@"
