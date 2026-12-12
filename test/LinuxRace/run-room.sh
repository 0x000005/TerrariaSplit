#!/bin/sh
set -eu
root=$(pwd)
server=$(realpath -e "$1")
world=$(realpath -e "$2")
case "$server" in "$root"/.build/*/TerrariaSplit.Race.Server) ;; *) exit 2 ;; esac
case "$world" in "$root"/test/Temp/*.wld) ;; *) exit 2 ;; esac
mkdir -p test/Temp/LinuxRace
work=$(mktemp -d "$root/test/Temp/LinuxRace/local-room-XXXXXXXX")
cp "$server" "$work/TerrariaSplit.Race.Server"
port=$(python3 -c 'import socket; sock=socket.socket(); sock.bind(("127.0.0.1",0)); print(sock.getsockname()[1])')
url="http://127.0.0.1:$port"
export XDG_DATA_HOME="$work/data" XDG_CONFIG_HOME="$work/config" XDG_CACHE_HOME="$work/cache"
(cd "$work" && exec ./TerrariaSplit.Race.Server --urls "$url") > "$work/server.log" 2>&1 &
pid=$!
trap 'kill "$pid" 2>/dev/null || true; wait "$pid" 2>/dev/null || true' EXIT
echo "Isolated Race test: $work"
for attempt in $(seq 1 100); do
    if curl -fs "$url" | grep -q 'TerrariaSplit Race Server'; then break; fi
    kill -0 "$pid"
    sleep 0.2
done
curl -fs "$url" | grep -q 'TerrariaSplit Race Server'
env -u WAYLAND_DISPLAY TERRARIA_SPLIT_ISOLATED_X11=1 TERRARIA_SPLIT_TEST_SUITE=Native \
    SDL_VIDEODRIVER=x11 SDL_AUDIO_DRIVER=dummy SDL_AUDIODRIVER=dummy FNA3D_FORCE_DRIVER=OpenGL \
    LIBGL_ALWAYS_SOFTWARE=1 XDG_SESSION_TYPE=x11 xvfb-run -a -s '-screen 0 1280x800x24 -nolisten tcp' \
    "$root/.build/publish/TerrariaSplit.Linux.Race.Smoke/release_linux-x64/TerrariaSplit.Linux.Race.Smoke" --room "$url" "$world"
