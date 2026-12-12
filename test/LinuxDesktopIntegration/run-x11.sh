#!/bin/sh
set -eu
task_root=$(pwd)
mkdir -p "$task_root/test/Temp/LinuxDesktopSmoke"
portable="$task_root/test/Temp/LinuxDesktopSmoke/native/extracted"
export LD_LIBRARY_PATH="$portable/usr/lib/x86_64-linux-gnu"
export PATH="$portable/usr/bin:$PATH"
export XKB_CONFIG_ROOT="$portable/usr/share/X11/xkb"
export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
task_display_file=$(mktemp "$task_root/test/Temp/LinuxDesktopSmoke/display.XXXXXX")
task_runtime=$(mktemp -d /tmp/terrariasplit-desktop.XXXXXX)
if [ -x "$portable/usr/bin/proot" ]; then
    mkdir "$task_runtime/.X11-unix"
    chmod 1777 "$task_runtime/.X11-unix"
    set -- "$portable/usr/bin/proot" -b "$task_runtime:/tmp" -b "$portable/usr/bin/xkbcomp:/usr/bin/xkbcomp" -b "$portable/usr/share/X11/xkb:/usr/share/X11/xkb" "$portable/usr/bin/Xvfb" -xkbdir "$XKB_CONFIG_ROOT"
else
    set -- Xvfb
fi
task_display_number=$((1000 + $$ % 30000))
"$@" ":$task_display_number" -displayfd 3 -screen 0 800x600x24 -nolisten tcp -ac 3> "$task_display_file" > "$task_root/test/Temp/LinuxDesktopSmoke/xvfb.log" 2>&1 &
task_xvfb_pid=$!
trap 'pkill -TERM -P "$task_xvfb_pid" 2>/dev/null || true; kill "$task_xvfb_pid" 2>/dev/null || true; rm -f "$task_display_file"; rmdir "$task_runtime/.X11-unix" "$task_runtime" 2>/dev/null || true' EXIT
task_attempt=0
until [ -s "$task_display_file" ]; do
    kill -0 "$task_xvfb_pid"
    task_attempt=$((task_attempt + 1))
    if [ "$task_attempt" -ge 100 ]; then exit 1; fi
    sleep .1
done
DISPLAY=":$(cat "$task_display_file")"
export DISPLAY
export TERRARIA_SPLIT_ISOLATED_X11=1
export DBUS_SESSION_BUS_ADDRESS="unix:path=$task_root/test/Temp/LinuxDesktopSmoke/no-session-bus"
task_executable="$task_root/.build/publish/TerrariaSplit.Linux.Desktop.Smoke/release_linux-x64/TerrariaSplit.Linux.Desktop.Smoke"
if [ -x "$portable/usr/bin/proot" ]; then
    "$portable/usr/bin/proot" -b "$task_runtime:/tmp" "$task_executable" --x11-isolated
else
    "$task_executable" --x11-isolated
fi
