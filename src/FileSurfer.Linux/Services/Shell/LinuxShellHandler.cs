using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using FileSurfer.Core;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// Extends <see cref="ILocalShellHandler"/> with support for shell commands.
/// </summary>
public interface IShellCommandHandler : ILocalShellHandler
{
    /// <summary>
    /// Executes a shell command in the command prompt.
    /// </summary>
    /// <param name="shellCommand">Shell command to execute</param>
    /// <param name="args">Arguments for the shell command's $variables</param>
    /// <returns>A <see cref="ValueResult{string}"/> representing the result stdout of the operation and potential errors.</returns>
    public ValueResult<string> ExecuteShellCommand(string shellCommand, params string[] args);
}

/// <summary>
/// Linux-specific implementation of <see cref="IShellHandler"/> for shell interactions.
/// Uses <see cref="System.Runtime.InteropServices"/> to interop with the Linux shell.
/// </summary>
public class LinuxShellHandler : IShellCommandHandler
{
    public IResult CreateFileLink(string filePath)
    {
        try
        {
            FileEntry f = new(filePath, LocalPathTools.Instance);
            string parentDir =
                Path.GetDirectoryName(filePath)
                ?? Path.GetPathRoot(filePath)
                ?? throw new ArgumentNullException(filePath);

            File.CreateSymbolicLink(FreeLinkPath(parentDir, $"{f.NameWoExtension} - link", f.Extension), filePath);
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    // Picture Tools' "Set as background", per desktop: KDE's plasma-apply-wallpaperimage, XFCE's
    // xfconf (every monitor's last-image), MATE's and Cinnamon's gsettings keys, and
    // org.gnome.desktop.background for GNOME and the rest.
    public IResult SetDesktopBackground(string imagePath)
    {
        if (!File.Exists(imagePath))
            return SimpleResult.Error($"\"{imagePath}\" doesn't exist.");

        string desktop = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty).ToUpperInvariant();
        string uri = new Uri(imagePath).AbsoluteUri;

        if (desktop.Contains("KDE"))
            return ExecuteCommand("plasma-apply-wallpaperimage", imagePath);

        if (desktop.Contains("XFCE"))
        {
            ValueResult<string> props = ExecuteCommand("xfconf-query", "-c", "xfce4-desktop", "-l");
            if (!props.IsOk)
                return props;
            Result result = Result.Ok();
            foreach (string prop in props.Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (prop.EndsWith("/last-image", StringComparison.Ordinal))
                    result.MergeResult(ExecuteCommand("xfconf-query", "-c", "xfce4-desktop", "-p", prop, "-s", imagePath));
            return result;
        }

        if (desktop.Contains("MATE"))
            return ExecuteCommand("gsettings", "set", "org.mate.background", "picture-filename", imagePath);

        if (desktop.Contains("CINNAMON"))
            return ExecuteCommand("gsettings", "set", "org.cinnamon.desktop.background", "picture-uri", uri);

        IResult light = ExecuteCommand("gsettings", "set", "org.gnome.desktop.background", "picture-uri", uri);
        if (!light.IsOk)
            return light;
        // GNOME 42+ has a separate dark-style wallpaper; older versions lack the key.
        _ = ExecuteCommand("gsettings", "set", "org.gnome.desktop.background", "picture-uri-dark", uri);
        return SimpleResult.Ok();
    }

    public IResult CreateLinkIn(string targetPath, string destinationDir)
    {
        try
        {
            bool isDir = Directory.Exists(targetPath);
            string name = Path.GetFileName(targetPath.TrimEnd('/'));
            string stem = isDir ? name : Path.GetFileNameWithoutExtension(name);
            string ext = isDir ? string.Empty : Path.GetExtension(name);

            string linkPath = Path.Combine(destinationDir, $"{stem} - link{ext}");
            for (int i = 2; File.Exists(linkPath) || Directory.Exists(linkPath) || IsLink(linkPath); i++)
                linkPath = Path.Combine(destinationDir, $"{stem} - link ({i}){ext}");

            if (isDir)
                Directory.CreateSymbolicLink(linkPath, targetPath);
            else
                File.CreateSymbolicLink(linkPath, targetPath);
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    // A dangling symlink reports neither File.Exists nor Directory.Exists.
    private static bool IsLink(string path) => new FileInfo(path).LinkTarget is not null;

    /// <summary>
    /// "name - link.ext", or "name - link (2).ext", "(3)"... when taken, as Explorer numbers
    /// its shortcuts.
    /// </summary>
    public static string FreeLinkPath(string dir, string stem, string extension)
    {
        string path = Path.Combine(dir, stem + extension);
        for (int n = 2; File.Exists(path) || Directory.Exists(path) || IsLink(path); n++)
            path = Path.Combine(dir, $"{stem} ({n}){extension}");
        return path;
    }

    public IResult CreateDirectoryLink(string dirPath)
    {
        try
        {
            string parentDir =
                Path.GetDirectoryName(dirPath)
                ?? Path.GetPathRoot(dirPath)
                ?? throw new ArgumentNullException(dirPath);

            Directory.CreateSymbolicLink(FreeLinkPath(parentDir, $"{Path.GetFileName(dirPath)} - link", string.Empty), dirPath);
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    // Always hand the file to xdg-open. ProcessStartInfo with UseShellExecute=true executes any
    // file that has an execute bit instead of opening it, and on NTFS/exFAT mounts every file has
    // one.
    public IResult OpenFile(string filePath)
    {
        try
        {
            using Process process = new();
            process.StartInfo = new ProcessStartInfo("xdg-open")
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(filePath) ?? string.Empty,
            };
            process.StartInfo.ArgumentList.Add(filePath);
            process.Start();
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    private const UnixFileMode AnyExecute =
        UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    // A program is an executable file that is an ELF binary (including AppImages) or a script
    // with a shebang. Other files with an execute bit (e.g. everything on an NTFS mount) are not.
    public bool IsRunnableProgram(string filePath)
    {
        if (OperatingSystem.IsWindows())
            return false;

        try
        {
            if ((File.GetUnixFileMode(filePath) & AnyExecute) == 0)
                return false;

            Span<byte> header = stackalloc byte[4];
            using FileStream stream = File.OpenRead(filePath);
            int read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            return IsProgramHeader(header[..read]);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Determines whether a file header marks a program: an ELF binary or a shebang script.
    /// </summary>
    public static bool IsProgramHeader(ReadOnlySpan<byte> header) =>
        header.StartsWith("\u007FELF"u8) || header.StartsWith("#!"u8);

    // Scripts that run when opened, as a .bat does in Explorer: shell scripts, and makeself
    // installers (.run).
    private static readonly HashSet<string> ScriptExtensions = new(StringComparer.OrdinalIgnoreCase) { ".sh", ".bash", ".run" };

    public static bool IsScript(string filePath) => ScriptExtensions.Contains(Path.GetExtension(filePath));

    private static ReadOnlySpan<byte> ElfMagic => "\u007FELF"u8;

    private static byte[] Header(string filePath)
    {
        byte[] header = new byte[4];
        using FileStream stream = File.OpenRead(filePath);
        int read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        return header[..read];
    }

    // Programs (ELF binaries, AppImages included), shell scripts and scripts with a #! line run
    // when opened, like an .exe, .bat or .ps1 in Explorer, whatever their execute bit.
    public bool RunsOnOpen(string filePath)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(filePath))
            return false;
        if (IsScript(filePath))
            return true;
        try
        {
            return IsProgramHeader(Header(filePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// How a script runs: its <c>#!</c> line's interpreter, else <c>sh</c> for a .run installer
    /// and <c>bash</c> (or <c>/bin/sh</c>) for a shell script; then the script's path.
    /// </summary>
    public static IReadOnlyList<string> ScriptCommand(string filePath, string? firstLine, Func<string, bool> onPath)
    {
        if (firstLine is not null && firstLine.StartsWith("#!", StringComparison.Ordinal)
            && firstLine[2..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } interpreter)
            return [.. interpreter, filePath];
        if (Path.GetExtension(filePath).Equals(".run", StringComparison.OrdinalIgnoreCase))
            return ["/bin/sh", filePath];
        return [onPath("bash") ? "bash" : "/bin/sh", filePath];
    }

    private static string? FirstLine(string filePath)
    {
        try
        {
            using StreamReader reader = new(filePath);
            return reader.ReadLine();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public IResult RunProgram(string filePath)
    {
        bool elf;
        try
        {
            elf = Header(filePath).AsSpan().StartsWith(ElfMagic);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SimpleResult.Error(ex.Message);
        }

        // A script runs through its interpreter (no execute bit needed) in a terminal window, as
        // a .bat gets a console in Explorer.
        if (!elf)
            return ShellMenus.ActionRunner.Start(
                ScriptCommand(filePath, FirstLine(filePath), ShellMenus.ActionRunner.OnPath),
                Path.GetDirectoryName(filePath) ?? "/",
                terminal: true
            );

        // A program can only be started with an execute bit: it's added for the owner, as
        // running it means the user wants it runnable.
        if (MakeExecutable(filePath) is { } error)
            return SimpleResult.Error(error);
        try
        {
            using Process process = new();
            process.StartInfo = new ProcessStartInfo(filePath)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(filePath) ?? string.Empty,
            };
            process.Start();
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    /// <summary>
    /// Adds the owner's execute bit when no execute bit is set; the reason when that fails.
    /// </summary>
    public static string? MakeExecutable(string filePath)
    {
        try
        {
            UnixFileMode mode = File.GetUnixFileMode(filePath);
            if ((mode & AnyExecute) == 0)
                File.SetUnixFileMode(filePath, mode | UnixFileMode.UserExecute);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"\"{Path.GetFileName(filePath)}\" can't be made runnable: {ex.Message}";
        }
    }

    public IResult OpenInNotepad(string filePath)
    {
        if (string.IsNullOrWhiteSpace(FileSurferSettings.NotepadApp))
            return SimpleResult.Error("Set notepad app in settings.");

        if (!ExecuteCommand("which", FileSurferSettings.NotepadApp).IsOk)
            return SimpleResult.Error($"Could not find :\"{FileSurferSettings.NotepadApp}\"");

        try
        {
            using Process process = new();
            process.StartInfo = GetShellPsi(
                new ProcessStartInfo(),
                "\"$1\" $2 \"$3\"",
                FileSurferSettings.NotepadApp,
                FileSurferSettings.NotepadAppArgs,
                filePath
            );
            process.Start();
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    public IResult OpenTerminalAt(string dirPath) => LaunchTerminal(dirPath, elevated: false);

    public IResult OpenElevatedTerminalAt(string dirPath) => LaunchTerminal(dirPath, elevated: true);

    private IResult LaunchTerminal(string dirPath, bool elevated)
    {
        if (string.IsNullOrWhiteSpace(FileSurferSettings.Terminal))
            return SimpleResult.Error("Set terminal in settings.");

        if (!Directory.Exists(dirPath))
            return SimpleResult.Error("Current directory does not exist.");

        // Terminals without a "start in folder" option (xterm, xdg-terminal-exec...) get the
        // folder as their working directory only. pkexec keeps the display variables, Wayland's
        // included, so the elevated terminal can open a window.
        string launch = string.IsNullOrWhiteSpace(FileSurferSettings.TerminalArgs)
            ? "\"$1\""
            : "\"$1\" $2 \"$3\"";
        string shellCommand = elevated
            ? "pkexec env DISPLAY=\"$DISPLAY\" XAUTHORITY=\"$XAUTHORITY\" WAYLAND_DISPLAY=\"$WAYLAND_DISPLAY\" XDG_RUNTIME_DIR=\"$XDG_RUNTIME_DIR\" " + launch
            : launch;
        try
        {
            using Process process = new();
            process.StartInfo = GetShellPsi(
                new ProcessStartInfo { WorkingDirectory = dirPath },
                shellCommand,
                FileSurferSettings.Terminal,
                FileSurferSettings.TerminalArgs,
                dirPath
            );
            process.Start();
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    public ValueResult<string> ExecuteCommand(string programName, params string[] args)
    {
        ProcessStartInfo psi = new()
        {
            FileName = programName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        return RunProcess(psi);
    }

    public Task<ValueResult<string>> ExecuteCommandAsync(string programName, params string[] args)
    {
        ProcessStartInfo psi = new()
        {
            FileName = programName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        return RunProcessAsync(psi);
    }

    public ValueResult<string> ExecuteShellCommand(string shellCommand, params string[] args) =>
        RunProcess(GetShellPsi(null, shellCommand, args));

    private static ProcessStartInfo GetShellPsi(
        ProcessStartInfo? baseInfo,
        string shellCommand,
        params string[] args
    )
    {
        baseInfo ??= new ProcessStartInfo
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        baseInfo.FileName = "/bin/sh";
        baseInfo.ArgumentList.Add("-c");
        baseInfo.ArgumentList.Add(shellCommand);
        baseInfo.ArgumentList.Add("--");

        foreach (string arg in args)
            baseInfo.ArgumentList.Add(arg);

        return baseInfo;
    }

    private static ValueResult<string> RunProcess(ProcessStartInfo processStartInfo)
    {
        using Process process = new();
        process.StartInfo = processStartInfo;
        try
        {
            process.Start();
            // Drain stderr concurrently: reading stdout to the end first deadlocks when the child
            // fills the stderr pipe buffer and blocks.
            Task<string> stdErrTask = process.StandardError.ReadToEndAsync();
            string stdOut = process.StandardOutput.ReadToEnd();
            string stdErr = stdErrTask.GetAwaiter().GetResult();
            process.WaitForExit();

            if (string.IsNullOrWhiteSpace(stdOut))
                stdOut = stdErr;

            if (string.IsNullOrWhiteSpace(stdErr))
                stdErr = stdOut;

            return process.ExitCode == 0
                ? ValueResult<string>.Ok(stdOut)
                : ValueResult<string>.Error(stdErr);
        }
        catch (Exception ex)
        {
            return ValueResult<string>.Error(ex.Message);
        }
    }

    private static async Task<ValueResult<string>> RunProcessAsync(
        ProcessStartInfo processStartInfo
    )
    {
        using Process process = new();
        process.StartInfo = processStartInfo;
        try
        {
            process.Start();

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();

            await process.WaitForExitAsync().ConfigureAwait(false);

            string stdOut = await stdoutTask.ConfigureAwait(false);
            string stdErr = await stderrTask.ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(stdOut))
                stdOut = stdErr;

            if (string.IsNullOrWhiteSpace(stdErr))
                stdErr = stdOut;

            return process.ExitCode == 0
                ? ValueResult<string>.Ok(stdOut)
                : ValueResult<string>.Error(stdErr);
        }
        catch (Exception ex)
        {
            return ValueResult<string>.Error(ex.Message);
        }
    }
}
