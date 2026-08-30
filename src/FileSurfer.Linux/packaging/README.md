# Linux packaging

Builds Winnux Explorer for the three major Linux packaging-format families plus Flatpak,
entirely inside Docker. The only requirement on the host is Docker (with `buildx`,
bundled by default in current Docker Desktop / Docker Engine) — not the .NET SDK,
`fpm`, or `flatpak-builder`.

```bash
npm run package:linux
# or directly:
bash src/FileSurfer.Linux/packaging/build.sh
```

Artifacts land in `dist/linux/<arch>/`:

| File | Covers | Built with |
|---|---|---|
| `winnuxexplorer_<version>-<iter>_<deb-arch>.deb` | Debian, Ubuntu, Mint, Pop!\_OS, ... | [`fpm.Dockerfile`](docker/fpm.Dockerfile) |
| `winnuxexplorer-<version>-<iter>.<rpm-arch>.rpm` | Fedora, RHEL, openSUSE, ... | [`fpm.Dockerfile`](docker/fpm.Dockerfile) |
| `winnuxexplorer-<version>-<iter>-<pacman-arch>.pkg.tar.zst` | Arch, Manjaro, EndeavourOS, ... | [`fpm.Dockerfile`](docker/fpm.Dockerfile) |
| `WinnuxExplorer.flatpak` | Any distro with Flatpak | [`flatpak.Dockerfile`](docker/flatpak.Dockerfile) |

## How it works

Both Dockerfiles are multi-stage:

1. **`build`** — `mcr.microsoft.com/dotnet/sdk:8.0` runs `dotnet publish` for
   `FileSurfer.Linux` as a self-contained executable (same as [`publish.sh`](../publish.sh)).
2. **`package`** — stages the published output plus the shared desktop entry, AppStream
   metadata, and icons (rasterized from [`FileSurfer-logo.svg`](../../FileSurfer.Core/Assets/FileSurfer-logo.svg)
   at build time) into the target layout, then hands it to the packager:
   - `fpm.Dockerfile` stages an FHS tree (`usr/bin`, `usr/lib/winnuxexplorer`, `usr/share/...`)
     and runs [`fpm`](https://fpm.readthedocs.io) three times (`-t deb`, `-t rpm`, `-t pacman`)
     to build all three native packages from that one staged tree.
   - `flatpak.Dockerfile` uses the `bilelmoussaoui/flatpak-github-actions` image, which
     ships `flatpak-builder` with `org.freedesktop.Platform`/`Sdk` `23.08` preinstalled,
     and stages [`flatpak/io.github.tcgm.WinnuxExplorer.yml`](flatpak/io.github.tcgm.WinnuxExplorer.yml)
     plus its sources into `/work`. That manifest's one module just copies in the
     already-built binaries — it never compiles anything inside the Flatpak sandbox.
3. **`export`** — for deb/rpm/pacman, a trailing `FROM scratch` stage holding just the
   built artifacts, so `docker buildx build --target export --output type=local,dest=...`
   copies them straight to the host without an intermediate container.

   Flatpak works differently: `flatpak-builder` shells out to `bubblewrap`, which needs to
   create Linux namespaces — not something a plain `docker build` `RUN` step is allowed to
   do (BuildKit runs those unprivileged). So `build.sh` instead builds the `flatpak.Dockerfile`
   only up through its `package` stage (`--load`ed as a local image, no export stage), then
   runs `flatpak-builder`/`flatpak build-bundle` itself via `docker run --privileged` against
   that image, with the output directory bind-mounted in directly.

## Options

```
packaging/build.sh [--version X.Y.Z] [--arch x64[,arm64]] [--only deb,rpm,arch,flatpak]
```

- `--version` defaults to the `version` field in the repo's root `package.json`.
- `--arch` defaults to `x64`. `arm64` is supported for the deb/rpm/pacman packages
  (dotnet cross-publishes fine); Flatpak stays x64-only for now since building it
  correctly for another architecture needs a matching runtime/SDK extension, which
  isn't worth the added complexity yet.
- `--only` picks which pass to run, not which individual package: `fpm` builds the
  `.deb`, `.rpm`, and `.pkg.tar.zst` together from one staged tree (building all three
  once staged is nearly free), so any of `deb`/`rpm`/`arch` runs that whole pass. Use it
  to skip the other pass entirely, e.g. `--only deb` for just the native packages, or
  `--only flatpak` for just the bundle.

## Shared packaging assets (`linux/`)

- [`filesurfer.desktop`](linux/filesurfer.desktop) — the `.desktop` entry (`Name=Winnux
  Explorer`, `Exec=winnuxexplorer`), used as-is by the deb/rpm/pacman build and copied
  into the Flatpak module. Kept this filename rather than renaming it — it's just a
  source file in this repo, not something installed under that name.
- [`io.github.tcgm.WinnuxExplorer.appdata.xml`](linux/io.github.tcgm.WinnuxExplorer.appdata.xml) —
  AppStream metadata (feeds GNOME/KDE software centers). The app ID and package/binary
  name (`winnuxexplorer`, not `filesurfer`) both live under `tcgm`'s own namespace rather
  than upstream's `io.github.janecea.FileSurfer` / `filesurfer`, so this fork's packages
  can't collide with (or be mistaken for) upstream FileSurfer's own if both are ever
  installed side by side.
- [`filesurfer-launcher.sh`](linux/filesurfer-launcher.sh) — thin `/usr/bin/winnuxexplorer`
  wrapper that `exec`s the real binary at `/usr/lib/winnuxexplorer/WinnuxExplorer`. Flatpak
  has its own variant ([`flatpak/filesurfer-launcher.sh`](flatpak/filesurfer-launcher.sh))
  pointing at `/app/lib/winnuxexplorer/` instead, since the sandbox roots everything under
  `/app`.

## CI

[`.github/workflows/build.yml`](../../../.github/workflows/build.yml) runs this on every
push to `master` and every PR (`linux` job), alongside a `windows` job publishing
`win-x64`/`win-arm64` via [`publish.bat`](../../FileSurfer.Windows/publish.bat) — both
upload their output as workflow artifacts. It only builds/uploads for inspection; it
doesn't attach anything to GitHub Releases.

## Known caveats

- Only `trash-cli` is declared as a hard package dependency (needed for
  [`LinuxBinInteraction`](../Services/Shell/LinuxBinInteraction.cs)'s trash support and
  available under the same name on Debian, Fedora, and Arch). `resvg` and `xdg-mime`
  (see the main [README](../../../README.md#on-linux)) are left as manual prerequisites
  rather than hard depends, since package availability/naming for `resvg` isn't consistent
  enough across all three repos to declare reliably.
- Inside the Flatpak sandbox, `trash-put`/`resvg` calls resolve to host binaries only if
  present in the runtime or on `PATH` via `--filesystem=host`; they are not bundled as
  Flatpak modules. Trash/SVG-icon features may be degraded in the Flatpak build until that's
  addressed separately (bundling those tools as proper Flatpak modules, or having the app
  shell out through `flatpak-spawn --host`).
