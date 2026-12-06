<p align="center">
  <img src=".github/images/FileSurfer-logo.png" alt="Winnux Explorer Logo" height="70">
</p>
<h1 align="center">Winnux Explorer</h1>
<h3 align="center">A Modern, Open-Source File Explorer for Linux and Windows</h3>

---

Winnux Explorer is an open-source file explorer for Linux and Windows built with AvaloniaUI,
forked from [FileSurfer](https://github.com/JANECEA/FileSurfer).
Winnux Explorer is designed for convenience and efficiency, targeting technical users while still providing a familiar and modern interface.
Your feedback is very welcome: if you encounter any bugs or have suggestions, please open an issue here on GitHub!

---

## 👥 **Contributors**

- **[JANECEA](https://github.com/JANECEA)** — original author and maintainer.
- **[TCGM](https://github.com/tcgm)** — ribbon UI and navigation overhaul, media preview and thumbnail support, the archive package installer (Windows and Linux), and the Docker-based Linux packaging pipeline (`.deb`/`.rpm`/Arch/Flatpak) and CI.

---

## ✨ **Features**  
All what you'd expect from a file manager plus some more:  

- **Git Integration**: Speed up basic interactions with Git repositories directly from the app.  
- **SFTP Integration**: Browse and easily interact with remote folders.
- **Directory synchronization**: Synchronize local directories with remote locations.
- **Image and text Pasting from Clipboard**: Paste images or text directly from your clipboard into folders.  
- **Batch Renaming**: Rename multiple files or directories at once.  
- **Undo & Redo**: Reverse most file operations with a simple undo/redo feature.

---

## 🖼️ **Screenshots**  
![Screenshot 1](.github/images/darkUI.png)  
*Dark interface using the list view in a Git repository.*

![Screenshot 1](.github/images/lightUI.png)  
*Light interface using the icon view.*

---

## 🚀 **Getting Started**  

### **On Linux**
Make sure to have the following command line tools installed!:
- [**resvg**](https://github.com/linebender/resvg): for handling svg icons.
- [**xdg-mime**](https://linux.die.net/man/1/xdg-mime): for resolving file mimetypes (most likely already installed).

### **Download and Install**  
1. Download the latest release from the [Releases Page](https://github.com/tcgm/WinnuxFileExplorer/releases/latest).  
2. Just extract the `.zip`, open the executable file.

Winnux Explorer keeps running in the background after its last window closes (like
Explorer, so windows open instantly) and starts at sign-in, with no taskbar button while no
window is open. To turn this off, untick *Options › Keep running in the background*. Before
replacing the files with a new version on Windows, close it with `WinnuxExplorer --quit`
(Windows can't replace a running program). On Linux the running copy notices the update and
hands over to the new version.

### **Build from Source**  
If you want to customize Winnux Explorer, you can build it from source. 
<br>
See the following section for detailed instructions.  

---

## 🛠️ **Building from Source**  

### **On Windows**
To build Winnux Explorer from source on Windows, you'll need the following:  

#### **Prerequisites**  
- [**.NET 8.0 SDK**](https://dotnet.microsoft.com/en-us/download/dotnet/8.0).
- [**Git for Windows**](https://git-scm.com/install/windows): (optional, for Git integration)  

#### **Steps**  
1. Install the [.NET Build Tools](https://visualstudio.microsoft.com/cs/visual-cpp-build-tools/).  
2. Open the *"Developer Command Prompt for VS 2022"* app on your computer.  
3. Run the following commands:  
   ```pwsh  
   dotnet restore <path to FileSurfer.Windows.csproj>  
   msbuild <path to FileSurfer.sln> /t:publish /p:Configuration=Release /p:DeployOnBuild=true  
   ```  
2. Locate the compiled executable at: ` "...\src\FileSurfer.Windows\bin\Release\net8.0-windows\WinnuxExplorer.exe" `

*(You can also use Visual Studio 2022/2026 to build the project.)*  

---

### **On Linux**
To build Winnux Explorer from source on Windows, you'll need the following:  

#### **Prerequisites**  
- [**.NET 8.0 SDK**](https://dotnet.microsoft.com/en-us/download/dotnet/8.0).
- [**Git for Linux**](https://git-scm.com/install/linux): (optional, for Git integration)  

#### **To Run**:
- [**resvg**](https://github.com/linebender/resvg): for handling svg icons.
- [**xdg-mime**](https://linux.die.net/man/1/xdg-mime): for resolving file mimetypes (most likely already installed).

#### **Steps**  
1. Run the following commands:  
   ```bash  
   dotnet build  <path to FileSurfer.Linux.csproj> -c Release
   ```  
2. Locate the compiled executable at: ` ".../src/FileSurfer.Linux/bin/Release/net8.0/WinnuxExplorer" `

#### **Packaging (.deb / .rpm / Arch / Flatpak)**
To build installable packages instead of running from a build output folder, use the
Docker-based packaging pipeline — it only needs Docker on the host:
```bash
npm run package:linux
```
Produces a `.deb`, `.rpm`, an Arch `.pkg.tar.zst`, and a `.flatpak` bundle in `dist/linux/`.
See [`src/FileSurfer.Linux/packaging/README.md`](src/FileSurfer.Linux/packaging/README.md) for details.

---

## 📚 **Documentation (WIP)**  

- **[User Guide](docs/UserGuide/UserGuide.md)**: Learn how to use Winnux Explorer's features.  
- **[Doxygen](https://tcgm.github.io/WinnuxFileExplorer/)**: Look around the generated doxygen documentation.

---

## 📦 **Dependencies**

Winnux Explorer relies on the following dependencies:  

### **Common**

#### .NET and Frameworks
- .NET 8.0  
- Avalonia UI  

#### NuGet Packages
- Avalonia (v11.3.9)  
- Avalonia.Desktop (v11.3.9)  
- Avalonia.Themes.Fluent (v11.3.9)  
- Avalonia.Fonts.Inter (v11.3.9)  
- ReactiveUI.Avalonia (v11.3.8)  
- LibGit2Sharp (v0.31.0)  
- SharpCompress (v0.41.0)  

### **Windows**

#### .NET and Frameworks
- Windows Forms

#### COM References
- Shell32 (GUID: `50a7e9b0-70ef-11d1-b75a-00a0c90564fe`)  
- IWshRuntimeLibrary (GUID: `f935dc20-1cf0-11d0-adb9-00c04fd58a0b`)  

### **Linux**

#### NuGet Packages
- Mono.Posix.NETStandard (v1.0.0)  
