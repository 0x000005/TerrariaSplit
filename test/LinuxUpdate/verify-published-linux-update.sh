#!/usr/bin/env bash
set -euo pipefail
umask 077

archive=$(realpath -e -- "${1:?Local archive path is required}")
report=$(realpath -e -- "${2:?Report directory is required}")
package_name=${3:?Versioned package root name is required}
require_log=false
if [[ $# == 4 && $4 == --require-log ]]; then require_log=true;
elif [[ $# != 3 ]]; then exit 2; fi
[[ $package_name =~ ^TerrariaSplit-v([0-9]+\.[0-9]+\.[0-9]+\.[0-9]+)-linux-x64$ ]] || exit 2
version=${BASH_REMATCH[1]}
repository=$(realpath -e -- "$(dirname -- "${BASH_SOURCE[0]}")/../..")
[[ $report == "$repository/test/Results/LinuxUpdate/"* ]] || exit 2
for tool in Xvfb xdpyinfo xdotool xwininfo python3 tar sha256sum cp; do command -v "$tool" >/dev/null; done

scratch=$(mktemp -d /tmp/terrariasplit-update-integration.XXXXXXXX)
scratch=$(realpath -e -- "$scratch")
[[ $(dirname -- "$scratch") == /tmp && $(basename -- "$scratch") == terrariasplit-update-integration.* ]] || exit 2
started=$(date -u +%FT%TZ)
stage=preparation
xvfb_pid=0
old_pid=0
helper_pid=0
new_pid=0
old_close=not-started
new_close=not-started
helper_exit=-1
work_cleaned=false
backup_verified=false
roots_clean=false
data_isolated=false
window_verified=false
application_log_present=false
completion_log_observed=false
scratch_removed=false
archive_hash=$(sha256sum -- "$archive")
archive_hash=${archive_hash%% *}
transaction=$(tr -d '-' </proc/sys/kernel/random/uuid)
work="$scratch/temporary/TerrariaSplit/updates/$transaction"
package="$work/$package_name"
target="$scratch/installed/$package_name"
backup="$target.backup-$transaction"
request="$work/install-request.json"
sentinel="$scratch/xdg-data/TerrariaSplit/integration-preserve.txt"
sentinel_before=
sentinel_after=
display_value=

find_owned_desktops() {
    python3 - "$scratch" <<'PY'
import os, sys
root = sys.argv[1] + "/"
for name in os.listdir("/proc"):
    if not name.isdecimal():
        continue
    try:
        executable = os.readlink("/proc/" + name + "/exe")
        if executable.startswith(root) and os.path.basename(executable).startswith("TerrariaSplit.Desktop"):
            print(name)
    except (FileNotFoundError, PermissionError, ProcessLookupError):
        pass
PY
}

is_running() {
    [[ $1 -gt 0 && -r /proc/$1/stat ]] || return 1
    [[ $(awk '{print $3}' "/proc/$1/stat") != Z ]]
}

stop_owned_desktop() {
    local pid=$1 executable
    is_running "$pid" || return 0
    executable=$(readlink -- "/proc/$pid/exe" || true)
    [[ $executable == "$scratch/"* ]] || return 1
    kill -TERM "$pid" 2>/dev/null || true
    for ((attempt=0; attempt<50; attempt++)); do
        is_running "$pid" || return 0
        sleep 0.1
    done
    kill -KILL "$pid" 2>/dev/null || true
    for ((attempt=0; attempt<50; attempt++)); do
        is_running "$pid" || return 0
        sleep 0.1
    done
    return 1
}

finish() {
    local result=$? pid cleanup_ok=true
    trap - EXIT
    set +e
    while read -r pid; do
        [[ -n $pid ]] || continue
        stop_owned_desktop "$pid" || cleanup_ok=false
    done < <(find_owned_desktops)
    if [[ $xvfb_pid -gt 0 ]]; then
        kill -TERM "$xvfb_pid" 2>/dev/null
        wait "$xvfb_pid" 2>/dev/null
    fi
    if [[ -f $scratch/xdg-data/TerrariaSplit/terrariasplit.log ]]; then
        application_log_present=true
        cp -- "$scratch/xdg-data/TerrariaSplit/terrariasplit.log" "$report/application.log"
        if grep -F -- 'update.install.completed' "$report/application.log" >"$report/update-completed-log.txt"; then completion_log_observed=true; fi
    fi
    if [[ -f $work/update-error.json ]]; then cp -- "$work/update-error.json" "$report/update-error.json"; fi
    if [[ -f $sentinel ]]; then
        sentinel_after=$(sha256sum -- "$sentinel")
        sentinel_after=${sentinel_after%% *}
    fi
    find "$scratch/xdg-data" -type f -printf '%P\n' >"$report/user-data-files.txt" 2>/dev/null
    if [[ $cleanup_ok == true && $(dirname -- "$scratch") == /tmp && $(basename -- "$scratch") == terrariasplit-update-integration.* && ! -L $scratch ]]; then
        rm -rf -- "$scratch"
        [[ ! -e $scratch ]] && scratch_removed=true
    fi
    if [[ $scratch_removed != true ]]; then result=1; fi
    python3 - "$report/result.json" "$result" "$stage" "$started" "$archive" "$archive_hash" "$package_name" "$scratch" \
        "$old_pid" "$helper_pid" "$new_pid" "$helper_exit" "$old_close" "$new_close" "$display_value" \
        "$window_verified" "$work_cleaned" "$backup_verified" "$roots_clean" "$data_isolated" "$scratch_removed" \
        "$sentinel_before" "$sentinel_after" "$application_log_present" "$completion_log_observed" "$require_log" <<'PY'
import datetime, json, sys
values = sys.argv[1:]
path = values.pop(0)
keys = ["exitCode", "lastStage", "startedUtc", "archive", "archiveSha256", "packageRoot", "temporaryRoot",
        "oldPid", "helperPid", "newPid", "helperExitCode", "oldClose", "newClose", "xvfbDisplay",
        "desktopWindowVerified", "updateWorkCleaned", "backupVerified", "installationRootsClean", "userDataIsolated",
        "temporaryCopiesRemoved", "userSentinelSha256Before", "userSentinelSha256After", "applicationLogPresent", "completionLogObserved", "requireLog"]
result = dict(zip(keys, values))
for key in ["exitCode", "oldPid", "helperPid", "newPid", "helperExitCode"]:
    result[key] = int(result[key])
for key in ["desktopWindowVerified", "updateWorkCleaned", "backupVerified", "installationRootsClean", "userDataIsolated", "temporaryCopiesRemoved", "applicationLogPresent", "completionLogObserved", "requireLog"]:
    result[key] = result[key] == "true"
result["finishedUtc"] = datetime.datetime.now(datetime.timezone.utc).isoformat()
result["passed"] = result["exitCode"] == 0
with open(path, "w", encoding="utf-8") as output:
    json.dump(result, output, indent=2)
PY
    if [[ $result == 0 ]]; then echo "PASS: published Linux update, real desktop readiness, helper exit, retained backup, isolated data and cleanup";
    else echo "FAIL: published Linux update integration at $stage; report: $report" >&2; fi
    exit "$result"
}
trap finish EXIT

mkdir -p -- "$scratch/home" "$scratch/xdg-data/TerrariaSplit" "$scratch/xdg-config" "$scratch/xdg-cache" \
    "$scratch/xdg-state" "$scratch/runtime" "$scratch/temporary" "$scratch/installed" "$work"
chmod 700 -- "$scratch/runtime"
export XDG_DATA_HOME="$scratch/xdg-data" XDG_CONFIG_HOME="$scratch/xdg-config" \
    XDG_CACHE_HOME="$scratch/xdg-cache" XDG_STATE_HOME="$scratch/xdg-state" XDG_RUNTIME_DIR="$scratch/runtime" \
    TMPDIR="$scratch/temporary" TMP="$scratch/temporary" TEMP="$scratch/temporary" TERRARIA_SPLIT_LOG_LEVEL=Debug \
    NO_AT_BRIDGE=1 SDL_AUDIODRIVER=dummy ALSOFT_DRIVERS=null
unset WAYLAND_DISPLAY DBUS_SESSION_BUS_ADDRESS XAUTHORITY PULSE_SERVER
printf 'isolated-user-data-%s\n' "$transaction" >"$sentinel"
sentinel_before=$(sha256sum -- "$sentinel")
sentinel_before=${sentinel_before%% *}

stage=extracting-package
tar --extract --gzip --file "$archive" --directory "$work" --no-same-owner
[[ -x $package/TerrariaSplit.Desktop && -f $package/Runtime/terrariasplit-update-manifest.json ]]
cp -a -- "$package" "$target"
printf 'old-installation-%s\n' "$transaction" >"$target/Assets/update-integration-old-marker.txt"

stage=starting-xvfb
# WSL's shared filesystem socket directory may be read-only. Keep the
# independent abstract Unix listener and disable both pathname Unix and TCP.
Xvfb -displayfd 3 -screen 0 1280x800x24 -nolisten unix -nolisten tcp -noreset 3>"$scratch/display-number" >"$report/xvfb.log" 2>&1 &
xvfb_pid=$!
for ((attempt=0; attempt<100; attempt++)); do
    [[ -s $scratch/display-number ]] && break
    is_running "$xvfb_pid" || exit 1
    sleep 0.1
done
[[ -s $scratch/display-number ]]
display_value=":$(<"$scratch/display-number")"
export DISPLAY="$display_value"
xdpyinfo >"$report/display-info.txt"

wait_for_window() {
    local pid=$1 destination=$2 window
    for ((attempt=0; attempt<300; attempt++)); do
        is_running "$pid" || return 1
        window=$(xdotool search --onlyvisible --pid "$pid" --name '^TerrariaSplit$' 2>/dev/null | head -n 1 || true)
        if [[ -n $window ]]; then
            printf '%s\n' "$window" >"$destination"
            return 0
        fi
        sleep 0.1
    done
    return 1
}

close_desktop() {
    local pid=$1 window_file=$2
    xdotool windowclose "$(<"$window_file")" 2>/dev/null || true
    for ((attempt=0; attempt<100; attempt++)); do
        is_running "$pid" || { echo window-close; return 0; }
        sleep 0.1
    done
    stop_owned_desktop "$pid"
    echo terminated-after-close-timeout
}

stage=starting-original-desktop
(cd -- "$target" && exec ./TerrariaSplit.Desktop) >"$report/original-desktop.log" 2>&1 &
old_pid=$!
wait_for_window "$old_pid" "$report/original-window-id.txt"
xwininfo -id "$(<"$report/original-window-id.txt")" >"$report/original-window.txt"

python3 - "$request" "$version" "$target" "$old_pid" <<'PY'
import json, sys
with open(sys.argv[1], "x", encoding="utf-8") as output:
    json.dump({"Version": sys.argv[2], "TargetDirectory": sys.argv[3], "ParentProcessId": int(sys.argv[4])}, output)
PY
cp -- "$request" "$report/install-request.json"
stage=starting-update-helper
(cd -- "$work" && exec "$package/TerrariaSplit.Desktop" --apply-linux-update "$request") >"$report/helper.log" 2>&1 &
helper_pid=$!
sleep 1
is_running "$helper_pid"
[[ -f $target/Assets/update-integration-old-marker.txt && ! -e $backup ]]
old_close=$(close_desktop "$old_pid" "$report/original-window-id.txt")
wait "$old_pid" || true

stage=waiting-for-helper-and-ready-desktop
for ((attempt=0; attempt<900; attempt++)); do
    if [[ -f $work/desktop-ready.json ]]; then cp -- "$work/desktop-ready.json" "$report/desktop-ready.json" 2>/dev/null || true; fi
    if [[ -f $work/install-complete ]]; then cp -- "$work/install-complete" "$report/install-complete" 2>/dev/null || true; fi
    is_running "$helper_pid" || break
    sleep 0.1
done
is_running "$helper_pid" && exit 1
set +e
wait "$helper_pid"
helper_exit=$?
set -e
[[ $helper_exit == 0 ]]
for ((attempt=0; attempt<100; attempt++)); do
    new_pid=0
    while read -r candidate; do
        executable=$(readlink -- "/proc/$candidate/exe" || true)
        if [[ $executable == "$target/TerrariaSplit.Desktop" ]]; then new_pid=$candidate; break; fi
    done < <(find_owned_desktops)
    [[ $new_pid -gt 0 ]] && break
    sleep 0.1
done
[[ $new_pid -gt 0 && $new_pid != "$old_pid" ]]
wait_for_window "$new_pid" "$report/updated-window-id.txt"
xwininfo -id "$(<"$report/updated-window-id.txt")" >"$report/updated-window.txt"
tr '\0' '\n' <"/proc/$new_pid/cmdline" >"$report/updated-command-line.txt"
grep -Fx -- '--cleanup-linux-update' "$report/updated-command-line.txt" >/dev/null
grep -Fx -- "$work" "$report/updated-command-line.txt" >/dev/null
window_verified=true

stage=verifying-backup-and-data-isolation
[[ -f $backup/Assets/update-integration-old-marker.txt && ! -e $target/Assets/update-integration-old-marker.txt ]]
cmp -- "$backup/Assets/update-integration-old-marker.txt" <(printf 'old-installation-%s\n' "$transaction")
python3 - "$target" "$backup" <<'PY'
import json, os, sys
for root in sys.argv[1:]:
    with open(os.path.join(root, "Runtime", "terrariasplit-update-manifest.json"), encoding="utf-8-sig") as source:
        manifest = json.load(source)
    assert manifest["schemaVersion"] == 1
    assert set(manifest["managedRoots"]) == set(os.listdir(root)), root
    assert not set(os.listdir(root)) & {"Settings", "Data", "Worlds", "terrariasplit.log"}, root
PY
backup_verified=true
roots_clean=true
for ((attempt=0; attempt<200; attempt++)); do
    [[ ! -e $work ]] && break
    sleep 0.1
done
[[ ! -e $work ]]
work_cleaned=true
[[ -d $XDG_DATA_HOME/TerrariaSplit/Settings && -d $XDG_DATA_HOME/TerrariaSplit/Data ]]
sentinel_after=$(sha256sum -- "$sentinel")
sentinel_after=${sentinel_after%% *}
[[ $sentinel_before == "$sentinel_after" ]]
data_isolated=true
if [[ $require_log == true ]]; then
    stage=verifying-completion-log
    for ((attempt=0; attempt<100; attempt++)); do
        if [[ -f $XDG_DATA_HOME/TerrariaSplit/terrariasplit.log ]] &&
            grep -F -- 'update.install.completed' "$XDG_DATA_HOME/TerrariaSplit/terrariasplit.log" >/dev/null; then
            completion_log_observed=true
            break
        fi
        sleep 0.1
    done
    [[ $completion_log_observed == true ]]
fi
new_close=$(close_desktop "$new_pid" "$report/updated-window-id.txt")
stage=completed
