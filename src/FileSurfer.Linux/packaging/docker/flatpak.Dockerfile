# Stages the image used to build a single-file WinnuxExplorer.flatpak bundle. Build context is
# the repo root; run this via packaging/build.sh rather than by hand — flatpak-builder
# itself (see build.sh) runs as `docker run --privileged` against the "package" target,
# because bubblewrap needs to create Linux namespaces, which a plain `docker build` RUN
# step is not permitted to do.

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

# ---- Stage 2: assemble the manifest directory ------------------------------------------
# flatpak-builder plus org.freedesktop.Platform/Sdk installed from Flathub when this image is
# built, so the runtime isn't tied to a prebuilt image (the ones available stopped at the
# end-of-life 23.08/24.08 runtimes). FREEDESKTOP_VERSION must match runtime-version in
# io.github.tcgm.WinnuxExplorer.yml.
FROM debian:trixie-slim AS package
ARG FREEDESKTOP_VERSION=25.08
RUN apt-get update && apt-get install -y --no-install-recommends \
        flatpak flatpak-builder elfutils ca-certificates \
    && rm -rf /var/lib/apt/lists/* \
    && flatpak remote-add --if-not-exists flathub https://dl.flathub.org/repo/flathub.flatpakrepo \
    && flatpak install -y --noninteractive flathub \
        "org.freedesktop.Platform//${FREEDESKTOP_VERSION}" "org.freedesktop.Sdk//${FREEDESKTOP_VERSION}"
# flatpak-builder's AppStream compose renders the SVG app icon through gdk-pixbuf, which needs
# the SVG loader. (Separate layer, so changing it doesn't re-download the runtime.)
RUN apt-get update && apt-get install -y --no-install-recommends librsvg2-common     && rm -rf /var/lib/apt/lists/*

ARG APP_VERSION=0.1.0

WORKDIR /work

COPY src/FileSurfer.Linux/packaging/flatpak/ ./
COPY src/FileSurfer.Linux/packaging/linux/filesurfer.desktop ./
COPY src/FileSurfer.Linux/packaging/linux/io.github.tcgm.WinnuxExplorer.appdata.xml ./
COPY src/FileSurfer.Core/Assets/FileSurfer-logo.svg ./
COPY --from=build /out/app/ ./app/
RUN chmod +x app/WinnuxExplorer

# Keep the bundled AppStream metadata's <release> (what `flatpak info` reports as
# Version) in sync with the actual version being built.
RUN sed -i \
        -e "s/<release version=\"[^\"]*\"/<release version=\"${APP_VERSION}\"/" \
        -e "s/date=\"[^\"]*\"/date=\"$(date -u +%Y-%m-%d)\"/" \
        io.github.tcgm.WinnuxExplorer.appdata.xml
