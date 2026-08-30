#!/bin/sh
# Flatpak variant of packaging/linux/filesurfer-launcher.sh: the app is staged under
# /app inside the sandbox rather than /usr on the host.
exec /app/lib/winnuxexplorer/WinnuxExplorer "$@"
