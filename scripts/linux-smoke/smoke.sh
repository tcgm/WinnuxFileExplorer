#!/bin/bash
# Runs inside the winnux-linux-smoke container (see run.sh).
#
# Usage: smoke.sh <wait-seconds> <screenshot-name> [app args...]
#
# Mounts expected:
#   /src  the repository (read-only); it is copied to /work without bin/obj/.git, so the
#         container's build never touches the host's build output
#   /out  output folder: screenshots, app.log, and the optional hook scripts below
#
# Optional hooks in /out:
#   setup.sh    sourced before the app starts (create files, write settings, trash-put ...)
#   actions.sh  sourced after <wait-seconds>, before the final screenshot
#               (xdotool clicks/keys; may take extra screenshots with `import -window root`)
set -e
WAIT=$1
SHOT=$2
shift 2

mkdir -p /work
cd /src && tar --exclude=bin --exclude=obj --exclude=.git -cf - . | tar -xf - -C /work
cd /work && dotnet build src/FileSurfer.Linux -v q -o /app 2>&1 | grep -E "error|Error\(s\)" || true

# A small, predictable home folder.
mkdir -p ~/Desktop ~/Documents ~/Downloads ~/Pictures ~/Music ~/Videos
echo hello > ~/Documents/notes.txt
mkdir -p ~/Documents/Projects ~/Documents/Photos

if [ -f /out/setup.sh ]; then source /out/setup.sh; fi

Xvfb :99 -screen 0 1400x900x24 >/dev/null 2>&1 &
export DISPLAY=:99
sleep 1

cd /app && (./WinnuxExplorer "$@" > /out/app.log 2>&1 &)
sleep "$WAIT"

if [ -f /out/actions.sh ]; then source /out/actions.sh; fi

import -window root "/out/$SHOT.png"
echo "app pid: $(pgrep -f WinnuxExplorer || echo 'not running (crashed?)')"
tail -5 /out/app.log
