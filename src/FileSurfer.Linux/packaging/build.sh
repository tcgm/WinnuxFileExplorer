#!/bin/bash
# Builds Winnux Explorer's Linux distribution packages entirely inside Docker — the host
# only needs Docker (with buildx) installed, not the .NET SDK, fpm, or flatpak-builder.
#
# Produces, per requested CPU architecture, into dist/linux/<arch>/:
#   - winnuxexplorer_<version>-<iter>_<deb-arch>.deb            (Debian, Ubuntu, Mint, Pop!_OS, ...)
#   - winnuxexplorer-<version>-<iter>.<rpm-arch>.rpm             (Fedora, RHEL, openSUSE, ...)
#   - winnuxexplorer-<version>-<iter>-<pacman-arch>.pkg.tar.zst  (Arch, Manjaro, EndeavourOS, ...)
#   - WinnuxExplorer.flatpak                                     (any distro with Flatpak)
#
# Usage:
#   packaging/build.sh [--version X.Y.Z] [--arch x64[,arm64]] [--only deb,rpm,arch,flatpak]
#
# --only accepts deb, rpm, arch, flatpak, but deb/rpm/arch aren't independently
# skippable: fpm builds all three from one staged tree in a single pass (cheap once
# staged), so any of "deb", "rpm", "arch" triggers that whole pass. Use --only to
# choose between that native-package pass and the separate flatpak pass, e.g.
# --only deb (or rpm, or arch) to skip flatpak, or --only flatpak to skip the rest.
#
# Examples:
#   packaging/build.sh                        # everything, linux-x64, version from package.json
#   packaging/build.sh --arch x64,arm64 --only deb   # deb+rpm+arch only, both architectures
#   packaging/build.sh --only flatpak                # flatpak only
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# `pwd -W` is a Git-Bash-on-Windows builtin that prints a native `C:/...`-style path
# instead of Git Bash's `/c/...` mangling — needed so `docker run -v` (which talks to
# the Windows/WSL Docker Desktop daemon, not Git Bash) can resolve the mount source. Real
# POSIX `pwd` has no `-W` flag, so this is a no-op everywhere else (Linux, macOS, WSL).
REPO_ROOT="$(cd "$SCRIPT_DIR/../../.." && { pwd -W 2>/dev/null || pwd; })"

VERSION="$(node -p "require('$REPO_ROOT/package.json').version" 2>/dev/null || echo "0.1.0")"
ARCHES="x64"
ONLY="deb,rpm,arch,flatpak"

while [[ $# -gt 0 ]]; do
    case "$1" in
        --version) VERSION="$2"; shift 2 ;;
        --arch) ARCHES="$2"; shift 2 ;;
        --only) ONLY="$2"; shift 2 ;;
        -h|--help) tail -n +2 "$0" | grep '^#' | cut -c3-; exit 0 ;;
        *) echo "Unknown argument: $1" >&2; exit 1 ;;
    esac
done

want() { [[ ",$ONLY," == *",$1,"* ]]; }

echo "Building Winnux Explorer $VERSION for: $ARCHES (targets: $ONLY)"
cd "$REPO_ROOT"

IFS=',' read -ra ARCH_LIST <<< "$ARCHES"
for arch in "${ARCH_LIST[@]}"; do
    case "$arch" in
        x64)   RID=linux-x64;   DEB_ARCH=amd64; RPM_ARCH=x86_64;  PACMAN_ARCH=x86_64  ;;
        arm64) RID=linux-arm64; DEB_ARCH=arm64; RPM_ARCH=aarch64; PACMAN_ARCH=aarch64 ;;
        *) echo "Unsupported --arch value: $arch (use x64 and/or arm64)" >&2; exit 1 ;;
    esac

    OUT_DIR="dist/linux/$arch"
    mkdir -p "$OUT_DIR"

    if want deb || want rpm || want arch; then
        echo "== $arch: deb/rpm/pacman via fpm =="
        docker buildx build \
            --file src/FileSurfer.Linux/packaging/docker/fpm.Dockerfile \
            --build-arg RID="$RID" \
            --build-arg APP_VERSION="$VERSION" \
            --build-arg DEB_ARCH="$DEB_ARCH" \
            --build-arg RPM_ARCH="$RPM_ARCH" \
            --build-arg PACMAN_ARCH="$PACMAN_ARCH" \
            --target export \
            --output "type=local,dest=$OUT_DIR" \
            .
    fi

    if want flatpak && [[ "$arch" == "x64" ]]; then
        echo "== $arch: flatpak =="
        IMAGE_TAG="winnuxexplorer-flatpak-builder:$arch"
        docker buildx build \
            --file src/FileSurfer.Linux/packaging/docker/flatpak.Dockerfile \
            --build-arg RID="$RID" \
            --build-arg APP_VERSION="$VERSION" \
            --target package \
            --tag "$IMAGE_TAG" \
            --load \
            .
        # flatpak-builder shells out to bubblewrap, which needs to create Linux namespaces —
        # not permitted inside a plain `docker build` RUN step, so this runs as its own
        # privileged container instead, writing the bundle straight to the host via a bind mount.
        docker run --rm --privileged \
            -v "$REPO_ROOT/$OUT_DIR:/out" \
            "$IMAGE_TAG" \
            sh -c 'flatpak-builder --disable-rofiles-fuse --force-clean --repo=/tmp/repo build-dir io.github.tcgm.WinnuxExplorer.yml && flatpak build-bundle /tmp/repo /out/WinnuxExplorer.flatpak io.github.tcgm.WinnuxExplorer'
    elif want flatpak; then
        echo "== $arch: skipping flatpak (only x64 is supported for now) =="
    fi

    echo "== $arch: done -> $OUT_DIR =="
    ls -la "$OUT_DIR"
done
