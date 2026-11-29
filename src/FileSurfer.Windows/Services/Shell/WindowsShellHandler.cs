using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using FileSurfer.Core;
using FileSurfer.Core.Extensions;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Windows.Services.Shell;

/// <summary>
/// Windows-specific implementation of <see cref="IShellHandler"/> for shell interactions.
/// Uses <see cref="System.Runtime.InteropServices"/> to interop with the Windows shell.
/// </summary>
#pragma warning disable SYSLIB1054
public class WindowsShellHandler : ILocalShellHandler
{
    public IResult CreateFileLink(string filePath) => CreateLink(filePath);

    public IResult CreateDirectoryLink(string dirPath) => CreateLink(dirPath);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, string value, uint winIni);

    private const uint SpiSetDeskWallpaper = 0x0014;
    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendChange = 0x02;

    // Picture Tools' "Set as background".
    public IResult SetDesktopBackground(string imagePath) =>
        SystemParametersInfo(SpiSetDeskWallpaper, 0, imagePath, SpifUpdateIniFile | SpifSendChange)
            ? SimpleResult.Ok()
            : SimpleResult.Error(new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error()).Message);

    public IResult CreateLinkIn(string targetPath, string destinationDir)
    {
        try
        {
            string name = Path.GetFileName(targetPath.TrimEnd('\\', '/'));
            string linkPath = Path.Combine(destinationDir, $"{name} - Shortcut.lnk");
            for (int i = 2; File.Exists(linkPath); i++)
                linkPath = Path.Combine(destinationDir, $"{name} - Shortcut ({i}).lnk");

            dynamic wshShell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic shortcut = wshShell.CreateShortcut(linkPath);
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = Path.GetDirectoryName(targetPath);
            shortcut.Save();
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    private static SimpleResult CreateLink(string path)
    {
        try
        {
            string linkName = Path.GetFileName(path) + " - Shortcut.lnk";
            string parentDir =
                Path.GetDirectoryName(path)
                ?? Path.GetPathRoot(path)
                ?? throw new ArgumentNullException(path);
            string linkPath = Path.Combine(parentDir, linkName);

            dynamic wshShell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic shortcut = wshShell.CreateShortcut(linkPath);

            shortcut.TargetPath = path;
            shortcut.WorkingDirectory = Path.GetDirectoryName(path);
            shortcut.Save();
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    // Explorer runs executables on open, so Windows never prompts.
    public bool IsRunnableProgram(string filePath) => false;

    public IResult RunProgram(string filePath) => OpenFile(filePath);

    public IResult OpenFile(string filePath)
    {
        try
        {
            using Process process = new();
            process.StartInfo = new ProcessStartInfo(filePath) { UseShellExecute = true };
            process.Start();
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    public IResult OpenInNotepad(string filePath)
    {
        if (string.IsNullOrWhiteSpace(FileSurferSettings.NotepadApp))
            return SimpleResult.Error("Set notepad app in settings.");

        ValueResult<ProcessStartInfo> psiResult = GetCmdPsi(
            FileSurferSettings.NotepadApp,
            FileSurferSettings.NotepadAppArgs,
            filePath
        );
        if (!psiResult.IsOk)
            return psiResult;

        try
        {
            using Process process = new();
            process.StartInfo = psiResult.Value;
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

        ValueResult<ProcessStartInfo> psiResult = GetCmdPsi(
            FileSurferSettings.Terminal,
            FileSurferSettings.TerminalArgs,
            "."
        );
        if (!psiResult.IsOk)
            return psiResult;

        psiResult.Value.WorkingDirectory = dirPath;
        if (elevated)
            psiResult.Value.Verb = "runas";
        try
        {
            using Process process = new();
            process.StartInfo = psiResult.Value;
            process.Start();
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    private static ValueResult<ProcessStartInfo> GetCmdPsi(
        string executablePath,
        string args,
        string filePath
    )
    {
        List<string> splitArgs = new();
        if (!string.IsNullOrWhiteSpace(args))
        {
            ValueResult<List<string>> result = SplitWindowsCommandLine(args);
            if (!result.IsOk)
                return ValueResult<ProcessStartInfo>.Error(result.Errors.First());

            splitArgs = result.Value;
        }
        ProcessStartInfo baseInfo = new() { FileName = executablePath, UseShellExecute = true };

        foreach (string arg in splitArgs)
            baseInfo.ArgumentList.Add(arg);

        baseInfo.ArgumentList.Add(filePath);
        return baseInfo.OkResult();
    }

    private static ValueResult<List<string>> SplitWindowsCommandLine(string commandLine)
    {
        IntPtr argv = CommandLineToArgvW(commandLine, out int argc);
        if (argv == IntPtr.Zero)
            return ValueResult<List<string>>.Error(
                $"Failed to parse arguments: \"{commandLine}\"."
            );

        try
        {
            List<string> args = new();
            for (int i = 0; i < argc; i++)
            {
                IntPtr p = Marshal.ReadIntPtr(argv, i * IntPtr.Size);
                args.Add(Marshal.PtrToStringUni(p)!);
            }
            return args.OkResult();
        }
        finally
        {
            _ = LocalFree(argv);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

    public ValueResult<string> ExecuteCommand(string programName, params string[] args)
    {
        ProcessStartInfo startInfo = new()
        {
            FileName = programName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
            startInfo.ArgumentList.Add(arg);

        return RunProcess(startInfo);
    }

    public Task<ValueResult<string>> ExecuteCommandAsync(string programName, params string[] args)
    {
        ProcessStartInfo startInfo = new()
        {
            FileName = programName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
            startInfo.ArgumentList.Add(arg);

        return RunProcessAsync(startInfo);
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
#pragma warning restore SYSLIB1054
