#!/bin/sh
set -eu
task_root=$(pwd)
mkdir -p "$task_root/test/Temp/LinuxObservation"
if ! command -v xvfb-run >/dev/null 2>&1; then
    printf '%s\n' 'Install Xvfb and xauth before running the native client smoke.' >&2
    exit 1
fi
if [ -r /tmp/.X149-lock ]; then
    task_existing_pid=$(tr -d '[:space:]' < /tmp/.X149-lock)
    if kill -0 "$task_existing_pid" 2>/dev/null; then
        printf '%s\n' 'Refusing to reuse an existing :149 display.' >&2
        exit 1
    fi
fi
exec xvfb-run --server-num=149 --server-args='-screen 0 1024x768x24 -nolisten tcp' \
    --error-file="$task_root/test/Temp/LinuxObservation/xvfb.log" \
    "$task_root/.build/publish/TerrariaSplit.Linux.Observation.Smoke/release_linux-x64/TerrariaSplit.Linux.Observation.Smoke" client-native "$@"
