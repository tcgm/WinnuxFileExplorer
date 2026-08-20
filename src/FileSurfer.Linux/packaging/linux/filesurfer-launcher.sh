#!/bin/sh
# Thin launcher installed on $PATH; the self-contained app lives under /usr/lib/filesurfer
# so it doesn't scatter dozens of files into /usr/bin.
exec /usr/lib/filesurfer/FileSurfer "$@"
