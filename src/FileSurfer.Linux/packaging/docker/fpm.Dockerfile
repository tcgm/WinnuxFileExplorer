# Builds WinnuxExplorer.deb / .rpm / .pkg.tar.zst for Debian-, Red Hat- and Arch-family
# distros from a single image, using fpm (https://fpm.readthedocs.io) as the packager.
# Build context is the repo root; run this via packaging/build.sh rather than by hand.

# ---- Stage 1: compile a self-contained publish of the app ----------------------------
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
ARG RID=linux-x64
WORKDIR /src
COPY src/ src/
RUN dotnet publish src/FileSurfer.Linux/FileSurfer.Linux.csproj \
        -c Release \
        -r "$RID" \
        --self-contained true \
        -p:PublishReadyToRun=true \
        -o /out/app

# ---- Stage 1b: the shell extension helper, a Windows program run under Wine -------------
# (right-click entries Windows programs in Wine build at runtime, such as 7-Zip's), 64-bit
# and 32-bit to match the Wine prefix.
FROM debian:bookworm-slim AS helper
RUN apt-get update && apt-get install -y --no-install-recommends gcc-mingw-w64-x86-64 gcc-mingw-w64-i686 \
    && rm -rf /var/lib/apt/lists/*
COPY src/ShellMenuHelper/winnux-shellmenu.c /src/
RUN mkdir -p /out && \
    x86_64-w64-mingw32-gcc -O2 -s -municode -static-libgcc -o /out/winnux-shellmenu.exe /src/winnux-shellmenu.c \
        -lole32 -loleaut32 -lshell32 -lshlwapi -luuid -luser32 -ladvapi32 && \
    i686-w64-mingw32-gcc -O2 -s -municode -static-libgcc -o /out/winnux-shellmenu32.exe /src/winnux-shellmenu.c \
        -lole32 -loleaut32 -lshell32 -lshlwapi -luuid -luser32 -ladvapi32

# ---- Stage 2: stage the FHS layout and hand it to fpm ---------------------------------
FROM debian:bookworm-slim AS package
RUN apt-get update && apt-get install -y --no-install-recommends \
        ruby ruby-dev build-essential rpm libarchive-tools zstd librsvg2-bin \
    && gem install --no-document fpm \
    && rm -rf /var/lib/apt/lists/*

ARG APP_VERSION=0.1.0
ARG ITERATION=1
ARG DEB_ARCH=amd64
ARG RPM_ARCH=x86_64
ARG PACMAN_ARCH=x86_64
ARG APP_ID=io.github.tcgm.WinnuxExplorer
# Package/binary name: deliberately not "filesurfer" — that's upstream FileSurfer's own
# package name, and reusing it would let this fork's .deb/.rpm/.pkg.tar.zst collide with
# (or be mistaken for) an actual FileSurfer package from the same distro's point of view.
# Kept as an ARG for flexibility, but filesurfer-launcher.sh hardcodes the "winnuxexplorer"
# path below — change both together if this is ever overridden.
ARG PKG_NAME=winnuxexplorer

WORKDIR /work
COPY --from=build /out/app/ stage/usr/lib/${PKG_NAME}/
COPY --from=helper /out/ stage/usr/lib/${PKG_NAME}/
COPY src/FileSurfer.Linux/packaging/linux/filesurfer-launcher.sh stage/usr/bin/${PKG_NAME}
COPY src/FileSurfer.Linux/packaging/linux/filesurfer.desktop stage/usr/share/applications/${APP_ID}.desktop
COPY src/FileSurfer.Linux/packaging/linux/io.github.tcgm.WinnuxExplorer.appdata.xml stage/usr/share/metainfo/${APP_ID}.appdata.xml
COPY src/FileSurfer.Core/Assets/FileSurfer-logo.svg stage/usr/share/icons/hicolor/scalable/apps/${APP_ID}.svg

# Keep the bundled AppStream metadata's <release> in sync with the actual package
# version being built, rather than whatever was last committed in the source file.
RUN sed -i \
        -e "s/<release version=\"[^\"]*\"/<release version=\"${APP_VERSION}\"/" \
        -e "s/date=\"[^\"]*\"/date=\"$(date -u +%Y-%m-%d)\"/" \
        stage/usr/share/metainfo/${APP_ID}.appdata.xml

RUN chmod 755 stage/usr/bin/${PKG_NAME} stage/usr/lib/${PKG_NAME}/WinnuxExplorer && \
    for size in 16 32 48 64 128 256; do \
        dir="stage/usr/share/icons/hicolor/${size}x${size}/apps"; \
        mkdir -p "$dir"; \
        rsvg-convert -w "$size" -h "$size" \
            "stage/usr/share/icons/hicolor/scalable/apps/${APP_ID}.svg" \
            -o "$dir/${APP_ID}.png"; \
    done

RUN mkdir -p /out && \
    common_args="-s dir -C stage -n ${PKG_NAME} -v ${APP_VERSION} --iteration ${ITERATION} \
        --license GPL-3.0-only \
        --vendor 'JANECEA & TCGM' \
        --maintainer 'TCGM <thecrazygamemaster@gmail.com>' \
        --url https://github.com/tcgm/WinnuxFileExplorer \
        --description 'A modern, open-source file explorer for Linux, built with AvaloniaUI.' \
        --category utils" && \
    # Runtime dependencies, named per distro family. Required: ICU and OpenSSL (.NET), the X11
    # client libraries and fontconfig (Avalonia), xdg-utils and shared-mime-info (opening files,
    # file types). Optional: ffmpeg (video thumbnails), resvg (SVG icons), pkexec (elevated
    # terminal), udisks2 (drives) and gvfs (network locations). Debian's ICU and OpenSSL package
    # names carry their version, hence the alternatives (Debian 12/13, Ubuntu 22.04-26.04).
    deb_deps="--depends 'libicu78 | libicu77 | libicu76 | libicu74 | libicu72 | libicu71 | libicu70' \
        --depends 'libssl3t64 | libssl3' \
        --depends libx11-6 --depends libice6 --depends libsm6 --depends libfontconfig1 \
        --depends xdg-utils --depends shared-mime-info \
        --deb-recommends ffmpeg --deb-recommends resvg --deb-recommends 'pkexec | policykit-1' \
        --deb-recommends udisks2 --deb-recommends gvfs" && \
    rpm_deps="--depends libicu --depends openssl-libs --depends libX11 --depends libICE \
        --depends libSM --depends fontconfig --depends xdg-utils --depends shared-mime-info \
        --rpm-tag 'Recommends: ffmpeg-free' --rpm-tag 'Recommends: resvg' \
        --rpm-tag 'Recommends: polkit' --rpm-tag 'Recommends: udisks2' --rpm-tag 'Recommends: gvfs'" && \
    pacman_deps="--depends icu --depends openssl --depends libx11 --depends libice \
        --depends libsm --depends fontconfig --depends xdg-utils --depends shared-mime-info \
        --pacman-optional-depends 'ffmpeg: video thumbnails' \
        --pacman-optional-depends 'resvg: SVG icons' \
        --pacman-optional-depends 'polkit: elevated terminal' \
        --pacman-optional-depends 'udisks2: drives' \
        --pacman-optional-depends 'gvfs: network locations'" && \
    eval fpm $common_args $deb_deps -t deb --architecture "${DEB_ARCH}" \
        -p "/out/${PKG_NAME}_${APP_VERSION}-${ITERATION}_${DEB_ARCH}.deb" usr && \
    eval fpm $common_args $rpm_deps -t rpm --architecture "${RPM_ARCH}" \
        -p "/out/${PKG_NAME}-${APP_VERSION}-${ITERATION}.${RPM_ARCH}.rpm" usr && \
    eval fpm $common_args $pacman_deps -t pacman --architecture "${PACMAN_ARCH}" \
        -p "/out/${PKG_NAME}-${APP_VERSION}-${ITERATION}-${PACMAN_ARCH}.pkg.tar.zst" usr

FROM scratch AS export
COPY --from=package /out/ /
