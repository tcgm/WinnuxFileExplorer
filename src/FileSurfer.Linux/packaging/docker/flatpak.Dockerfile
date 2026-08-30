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
# This image ships flatpak-builder plus a preinstalled org.freedesktop.Platform/Sdk 23.08,
# matching runtime-version in io.github.tcgm.WinnuxExplorer.yml — no network access needed
# to fetch the runtime at build/run time.
FROM bilelmoussaoui/flatpak-github-actions:freedesktop-23.08 AS package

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
