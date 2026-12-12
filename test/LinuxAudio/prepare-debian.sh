#!/bin/sh
set -eu

# Download/extract only; this script never installs packages or starts a server.
workspace=$(CDPATH= cd -- "$(dirname -- "$0")/../.." && pwd)
private="$workspace/test/Temp/LinuxAudio/debian"
mkdir -p "$private/packages" "$private/root"
cd "$private/packages"
apt-get download pulseaudio=17.0+dfsg1-2+b1 pulseaudio-utils=17.0+dfsg1-2+b1 libltdl7 libtdb1 libwrap0
for package in ./*.deb; do
    dpkg-deb -x "$package" "$private/root"
done
printf 'Private Debian audio tools: %s\n' "$private/root"
