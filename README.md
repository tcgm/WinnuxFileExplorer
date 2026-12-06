<p align="center">
  <img src=".github/images/FileSurfer-logo.png" alt="Winnux Explorer Logo" height="70">
</p>
<h1 align="center">Winnux Explorer</h1>
<h3 align="center">The Windows 10 File Explorer, Open-Source, for Linux and Windows</h3>

---

Winnux Explorer is an open-source file explorer for Linux and Windows built with AvaloniaUI,
forked from [FileSurfer](https://github.com/JANECEA/FileSurfer). It looks and works like the
Windows 10 File Explorer, so it feels familiar on either system, and adds Git, SFTP and other
extras for technical users.
Your feedback is very welcome: if you encounter any bugs or have suggestions, please open an issue here on GitHub!

---

## 👥 **Contributors**

- **[JANECEA](https://github.com/JANECEA)** — original author and maintainer.
- **[TCGM](https://github.com/tcgm)** — the Windows 10 File Explorer experience (ribbon, navigation pane, This PC, Quick access, Explorer's dialogs and shortcuts), media preview and thumbnails, the archive package installer (Windows and Linux), the background copy for instant windows, and the Docker-based Linux packaging pipeline (`.deb`/`.rpm`/Arch/Flatpak) and CI.

---

## ✨ **Features**
Progress against the Windows 10 File Explorer is tracked in the [roadmap](docs/WinnuxRoadmap.md).

**Explorer's interface**
- Ribbon with Home, Share and View tabs, contextual tabs (Search, Picture, Drive and Compressed Folder Tools), a minimized mode and the Quick Access Toolbar.
- Navigation pane with Quick access, This PC, Network and drives; This PC shows folders, drives with capacity bars, and network locations.
- Every view mode (Extra large icons to Details, Tiles and Content), sortable, resizable and reorderable Details columns, Group by, and view settings remembered per folder.
- Preview pane (images, video, text, PDF and documents) and Details pane, which can also edit picture and music properties.
- Address bar with breadcrumbs, autocomplete and history; Back, Forward, Up and Recent locations.
- Explorer's keyboard shortcuts, context menus, Send to, New › templates, Open with, and Properties (including several items at once, permissions and drive pages).
- Right-click entries other programs add, as in Explorer: shell extensions and registered verbs on Windows (7-Zip, TortoiseSVN, "Open with Code"...); on Linux, KDE service menus, Nemo and Thunar actions, FileManager-Actions and Nautilus scripts, Windows programs installed in Wine (including their shell extensions), plus Winnux's own "Open with Code", 7-Zip, Git, VLC, Meld and similar entries for apps that add them only on Windows.

**Files**
- Copy and move with Explorer's progress, Replace or Skip and *Let me decide* dialogs; drag and drop, including right-drag.
- Undo and redo for almost every operation, including renames, deletes, archives, extraction and Recycle Bin restores.
- Recycle Bin view with Restore and Empty (the freedesktop.org Trash on Linux).
- Search as you type, content search, the system index (Windows Search, plocate/locate) and Explorer's Refine filters.
- Zip files browse as folders; compress to zip, 7z, tar, tar.gz and tar.bz2, and Extract all.
- Drives: mount, eject, format and drive tools (udisks2 on Linux); network locations (SMB, SFTP and others).

**Extras**
- **Git integration**: speed up basic Git operations right from the app.
- **SFTP integration** and **directory synchronization** with remote folders.
- **Folder tabs**, including tear-out into new windows and restoring tabs at startup (off by default, like Windows 10).
- **Paste images or text** from the clipboard straight into a folder as files.
- **Batch renaming** of many files at once.
- **Instant windows**: Winnux keeps running in the background, like Explorer, so new windows open in about 0.2 s (see [Running in the background](#running-in-the-background)).

---

## 🖼️ **Screenshots**
![Screenshot 1](.github/images/darkUI.png)
*Dark theme: This PC with the View tab of the ribbon.*

![Screenshot 2](.github/images/lightUI.png)
*Light theme: the same window.*

---

## 🚀 **Getting Started**

Download the latest release from the [Releases page](https://github.com/tcgm/WinnuxFileExplorer/releases/latest).

### **Windows**
Download `WinnuxExplorer-win-x64-<version>.zip` (or `win-arm64` for ARM PCs), extract it anywhere
and run `WinnuxExplorer.exe`. No installation is needed.

### **Linux**
Pick the package for your distribution:

| Distribution | File | Install with |
|---|---|---|
| Debian, Ubuntu, Mint | `winnuxexplorer_<version>-1_amd64.deb` | `sudo apt install ./winnuxexplorer_*.deb` |
| Fedora, openSUSE | `winnuxexplorer-<version>-1.x86_64.rpm` | `sudo dnf install ./winnuxexplorer-*.rpm` |
| Arch, Manjaro | `winnuxexplorer-<version>-1-x86_64.pkg.tar.zst` | `sudo pacman -U winnuxexplorer-*.pkg.tar.zst` |
| Any (Flatpak) | `WinnuxExplorer.flatpak` | `flatpak install --user WinnuxExplorer.flatpak` |

The packages install what the app needs. A few optional tools add features when installed:
**ffmpeg** (video thumbnails), **udisks2** (drives), **gvfs** (network
locations) and **polkit** (administrator retries and elevated terminals). Fewer of these work
inside the Flatpak's sandbox, so the native packages are the most complete.

### **Running in the background**
Like Explorer, Winnux Explorer keeps running after its last window closes, so new windows open
almost instantly. It starts at sign-in and has no taskbar button while no window is open. In the
Flatpak, your desktop may ask once whether Winnux may run in the background. To turn this off,
untick *Options › Keep running in the background*.

**Updating:** on Windows, close the background copy with `WinnuxExplorer --quit` before replacing
its files (Windows can't replace a running program). On Linux the running copy notices the
update and hands over to the new version.

---

## 🛠️ **Building from Source**

### **On Windows**

#### **Prerequisites**
- [**.NET 8.0 SDK**](https://dotnet.microsoft.com/en-us/download/dotnet/8.0).
- [**Visual Studio 2022/2026**](https://visualstudio.microsoft.com/) or the [**Build Tools for Visual Studio**](https://visualstudio.microsoft.com/visual-cpp-build-tools/) with the **Desktop development with C++** workload (MSBuild is needed for the Shell32 COM references, and the C compiler for the small shell extension helper that shows programs' right-click entries; add the ARM64 C++ tools for the ARM64 build).
- [**Git for Windows**](https://git-scm.com/install/windows) (optional, for Git integration).

#### **Steps**
1. Run the publish script, which finds MSBuild itself:
   ```bat
   src\FileSurfer.Windows\publish.bat
   ```
2. The app is in `src\FileSurfer.Windows\bin\Publish\net8.0-windows\win-x64\WinnuxExplorer.exe` (and `win-arm64`).

*(You can also open `src\FileSurfer.sln` in Visual Studio and build or run `FileSurfer.Windows`.)*

---

### **On Linux**

#### **Prerequisites**
- [**.NET 8.0 SDK**](https://dotnet.microsoft.com/en-us/download/dotnet/8.0).
- [**Git**](https://git-scm.com/install/linux) (optional, for Git integration).
- To run: `xdg-utils` and `shared-mime-info` (usually already installed), plus the optional tools listed under [Linux](#linux) above.

#### **Steps**
1. For a quick development build:
   ```bash
   dotnet run --project src/FileSurfer.Linux
   ```
2. For a release build (self-contained and precompiled, so it starts faster):
   ```bash
   src/FileSurfer.Linux/publish.sh
   ```
   The app is in `src/FileSurfer.Linux/bin/Publish/net8.0/linux-x64/WinnuxExplorer` (and `linux-arm64`).

#### **Packaging (.deb / .rpm / Arch / Flatpak)**
To build installable packages, use the Docker-based packaging pipeline; it only needs Docker on
the host:
```bash
npm run package:linux
```
This produces a `.deb`, an `.rpm`, an Arch `.pkg.tar.zst` and a `.flatpak` bundle in `dist/linux/`.
See [`src/FileSurfer.Linux/packaging/README.md`](src/FileSurfer.Linux/packaging/README.md) for details.

### **Tests**
```bash
dotnet test src/tests/Tests.Core
dotnet test src/tests/Tests.Windows   # on Windows
dotnet test src/tests/Tests.Linux     # on Linux
```

### **Releases**
Pushing a `v*` tag makes the [Build workflow](.github/workflows/build.yml) build every package
and publish them as a GitHub release.

---

## 📚 **Documentation (WIP)**

- **[User Guide](docs/UserGuide/UserGuide.md)**: learn how to use Winnux Explorer's features.
- **[Roadmap](docs/WinnuxRoadmap.md)**: how close each area is to the Windows 10 File Explorer.
- **[Doxygen](https://tcgm.github.io/WinnuxFileExplorer/)**: browse the generated Doxygen documentation.

---

## 📦 **Dependencies**

### **Common**

#### .NET and Frameworks
- .NET 8.0
- Avalonia UI

#### NuGet Packages
- Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Fonts.Inter (v11.3.13)
- ReactiveUI.Avalonia (v11.3.8)
- LibGit2Sharp (v0.31.0)
- SharpCompress (v0.50.0)
- SSH.NET (v2025.1.0)
- TagLibSharp (v2.3.0)
- LibVLCSharp.Avalonia (v3.9.7.1)
- AnimatedImage.Avalonia (v2.1.4)

### **Windows**

#### .NET and Frameworks
- Windows Forms

#### NuGet Packages
- VideoLAN.LibVLC.Windows (v3.0.23.1)
- System.Data.OleDb (v8.0.1)

#### COM References
- Shell32 (GUID: `50a7e9b0-70ef-11d1-b75a-00a0c90564fe`)
- IWshRuntimeLibrary (GUID: `f935dc20-1cf0-11d0-adb9-00c04fd58a0b`)

### **Linux**

#### NuGet Packages
- Mono.Posix.NETStandard (v1.0.0)
- Tmds.DBus.Protocol (v0.21.2)
