#!/bin/sh
set -eu
unset WAYLAND_DISPLAY DBUS_SESSION_BUS_ADDRESS
export XDG_SESSION_TYPE=x11
mkdir -p test/Temp/LinuxZenith
exec xvfb-run --auto-servernum --server-num=151 --error-file=test/Temp/LinuxZenith/xvfb.log \
    --server-args="-screen 0 1024x768x24 -nolisten tcp" \
    env TERRARIA_SPLIT_ISOLATED_X11=1 .build/publish/TerrariaSplit.Linux.Zenith.Smoke/release_linux-x64/TerrariaSplit.Linux.Zenith.Smoke --x11
