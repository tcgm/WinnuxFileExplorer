using System;
using System.IO;
using FileSurfer.Core;

namespace FileSurfer.Windows;

/// <summary>
/// Provides Windows-specific default settings.
/// </summary>
public class WindowsDefaultSettingsProvider : IDefaultSettingsProvider
{
    public void PopulateDefaults(SettingsRecord settingsRecord)
    {
        settingsRecord.notepadApp = "notepad.exe";
        settingsRecord.notepadAppArgs = string.Empty;
        // Windows Terminal when installed (its app alias lives in WindowsApps), else PowerShell.
        if (WindowsTerminalInstalled())
        {
            settingsRecord.terminal = "wt.exe";
            settingsRecord.terminalArgs = "-d";
        }
        else
        {
            settingsRecord.terminal = "powershell";
            settingsRecord.terminalArgs = "-NoExit -Command Set-Location";
        }
    }

    private static bool WindowsTerminalInstalled()
    {
        string alias = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft",
            "WindowsApps",
            "wt.exe"
        );
        if (File.Exists(alias))
            return true;

        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
            if (dir.Length > 0 && File.Exists(Path.Combine(dir, "wt.exe")))
                return true;
        return false;
    }
}
