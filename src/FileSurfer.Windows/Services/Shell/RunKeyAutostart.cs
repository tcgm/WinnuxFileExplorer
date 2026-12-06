using System;
using System.Runtime.Versioning;
using FileSurfer.Core;
using FileSurfer.Core.Services.Shell;
using Microsoft.Win32;

namespace FileSurfer.Windows.Services.Shell;

/// <summary>
/// Starts the app in the background at sign-in from the current user's Run key. Turning it off
/// in Task Manager's Startup tab (StartupApproved) keeps working: only the command is written.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RunKeyAutostart : IAutostart
{
    /// <summary>
    /// The value's name under the Run key.
    /// </summary>
    public const string ValueName = "WinnuxExplorer";

    private readonly string _keyPath;

    /// <param name="keyPath">The key under HKEY_CURRENT_USER (tests use their own).</param>
    public RunKeyAutostart(string keyPath = @"Software\Microsoft\Windows\CurrentVersion\Run") =>
        _keyPath = keyPath;

    /// <summary>
    /// The command written for <paramref name="executablePath"/>.
    /// </summary>
    public static string CommandFor(string executablePath) =>
        $"\"{executablePath}\" {BackgroundInstance.BackgroundFlag}";

    public void Enable(string executablePath)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(_keyPath, writable: true);
        string command = CommandFor(executablePath);
        if (!string.Equals(key.GetValue(ValueName) as string, command, StringComparison.Ordinal))
            key.SetValue(ValueName, command, RegistryValueKind.String);
    }

    public void Disable()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_keyPath, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
