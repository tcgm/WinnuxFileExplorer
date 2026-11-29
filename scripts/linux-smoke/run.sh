#!/bin/bash
# Builds the Linux app in a container, starts it on a virtual display (Xvfb) and saves a
# screenshot. Works from Linux, macOS or Windows (Git Bash) with Docker.
#
# Usage: scripts/linux-smoke/run.sh <out-dir> [wait-seconds] [screenshot-name] [app args...]
#   e.g. scripts/linux-smoke/run.sh /tmp/smoke 15 start /root/Documents
#
# Put setup.sh / actions.sh in <out-dir> to prepare files or drive the UI with xdotool
# (see smoke.sh).
set -e
# Absolute path in the form Docker accepts: on Git Bash `pwd -W` gives "C:/..." (a "/c/..." path
# would be read as a path inside Docker's Linux VM); elsewhere plain `pwd`.
abspath() { (cd "$1" && (pwd -W 2>/dev/null || pwd)); }

HERE="$(abspath "$(dirname "$0")")"
REPO="$(abspath "$HERE/../..")"
mkdir -p "$1"
OUT="$(abspath "$1")"
WAIT="${2:-15}"
SHOT="${3:-screenshot}"
shift $(( $# < 3 ? $# : 3 ))

docker build -q -t winnux-linux-smoke "$HERE" > /dev/null
cp "$HERE/smoke.sh" "$OUT/.smoke.sh"

# MSYS_NO_PATHCONV keeps Git Bash on Windows from rewriting the container paths.
MSYS_NO_PATHCONV=1 docker run --rm \
    -v "$REPO:/src:ro" \
    -v "$OUT:/out" \
    winnux-linux-smoke bash /out/.smoke.sh "$WAIT" "$SHOT" "$@"

echo "Screenshot: $OUT/$SHOT.png"
