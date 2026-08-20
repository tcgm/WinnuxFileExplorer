#!/bin/bash
set -e
# Paths below are relative to this script's own directory, not the caller's cwd
# (npm run invokes it from the repo root).
cd "$(dirname "${BASH_SOURCE[0]}")"
PROJ="FileSurfer.Linux.csproj"
OUT_BASE="bin/Publish/net8.0/"

rm -rf $OUT_BASE

for arch in linux-x64 linux-arm64; do
    echo "Publishing $arch..."
    dotnet publish "$PROJ" -c Release -r "$arch" --self-contained true -p:PublishReadyToRun=true -o "$OUT_BASE/$arch"
done

echo "Done."