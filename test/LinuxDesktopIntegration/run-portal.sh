#!/bin/sh
set -eu
if [ "${TERRARIA_SPLIT_DESKTOP_PRIVATE_BUS:-}" != "1" ]; then
    unset DBUS_SESSION_BUS_ADDRESS
    exec dbus-run-session -- env TERRARIA_SPLIT_DESKTOP_PRIVATE_BUS=1 sh "$0"
fi
task_root=$(pwd)
export PYTHONPATH="$task_root/test/Temp/LinuxDesktopSmoke/python"
export LD_LIBRARY_PATH="$task_root/test/Temp/LinuxDesktopSmoke/native/extracted/usr/lib/x86_64-linux-gnu"
export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
unset DISPLAY WAYLAND_DISPLAY
python3 "$task_root/test/LinuxDesktopIntegration/fake-portal.py" &
task_portal_pid=$!
trap 'kill "$task_portal_pid" 2>/dev/null || true; wait "$task_portal_pid" 2>/dev/null || true' EXIT
task_attempt=0
until dbus-send --session --dest=org.freedesktop.DBus --type=method_call --print-reply /org/freedesktop/DBus org.freedesktop.DBus.NameHasOwner string:org.freedesktop.portal.Desktop | grep -q 'boolean true'; do
    kill -0 "$task_portal_pid"
    task_attempt=$((task_attempt + 1))
    if [ "$task_attempt" -ge 100 ]; then exit 1; fi
    sleep .1
done
"$task_root/.build/publish/TerrariaSplit.Linux.Desktop.Smoke/release_linux-x64/TerrariaSplit.Linux.Desktop.Smoke" --portal
