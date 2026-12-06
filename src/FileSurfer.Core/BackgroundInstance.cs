using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Core;

/// <summary>
/// Keeping the app running in the background, as Explorer's process always is, so that a new
/// window opens in the running process instead of cold-starting one. The copy started at login
/// (<see cref="BackgroundFlag"/>) has no window, so it has no taskbar button.
/// </summary>
public static class BackgroundInstance
{
    /// <summary>
    /// Starts without a window (the login entry); exits at once if a copy is already running.
    /// </summary>
    public const string BackgroundFlag = "--background";

    /// <summary>
    /// Asks the running copy to exit (for updates: on Windows its files can't be replaced while
    /// it runs).
    /// </summary>
    public const string QuitFlag = "--quit";

    /// <summary>
    /// Set for a process started by a running copy whose files were replaced (an update): it
    /// must not hand its launch back.
    /// </summary>
    public const string FreshStartVariable = "WINNUX_FRESH_START";

    /// <summary>
    /// The launch's first step, before settings or the UI toolkit are loaded (a launch that is
    /// handed over is most of the time to a window): passes <paramref name="args"/> to a running
    /// copy if one is listening. A listening copy means windows share one process, so the
    /// settings needn't be read to know that. <see langword="true"/>: this process should exit.
    /// </summary>
    public static bool HandOffIfRunning(string[] args)
    {
        if (Environment.GetEnvironmentVariable(FreshStartVariable) == "1")
            return false;
        using SingleInstance instance = new(SingleInstance.DefaultPipeName);
        if (IsQuit(args))
        {
            instance.TrySendToRunning([QuitFlag]);
            return true;
        }
        if (!SingleInstance.PipeMayExist(SingleInstance.DefaultPipeName))
            return false;
        if (IsBackgroundStart(args))
            return true; // a copy is already running
        return instance.TrySendToRunning(args);
    }

    /// <summary>
    /// Whether a launch with <paramref name="args"/> is the login start (no window).
    /// </summary>
    public static bool IsBackgroundStart(IReadOnlyList<string>? args) =>
        args?.Any(a => a == BackgroundFlag) == true;

    /// <summary>
    /// Whether <paramref name="args"/> ask the running copy to exit.
    /// </summary>
    public static bool IsQuit(IReadOnlyList<string>? args) => args?.Any(a => a == QuitFlag) == true;

    /// <summary>
    /// <paramref name="args"/> without the app's own flags (what's left are folders to open).
    /// </summary>
    public static string[] WithoutFlags(IReadOnlyList<string>? args) =>
        args?.Where(a => a is not (BackgroundFlag or QuitFlag)).ToArray() ?? [];

    /// <summary>
    /// Whether the process stays alive with no windows open: the setting is on and launches
    /// come to this process (not "Launch folder windows in a separate process").
    /// </summary>
    public static bool KeepRunning =>
        FileSurferSettings.StayInBackground && !FileSurferSettings.LaunchWindowsInSeparateProcess;

    /// <summary>
    /// Makes the login entry match the setting. Development builds (Debug, or
    /// <c>WINNUX_NO_AUTOSTART=1</c>) and Flatpak (whose sandbox paths mean nothing to the host's
    /// session) leave login entries alone entirely.
    /// </summary>
    public static void SyncAutostart(IAutostart? autostart)
    {
        if (autostart is null || !ManagesAutostart || Environment.ProcessPath is not { } exe)
            return;
        try
        {
            if (KeepRunning)
                autostart.Enable(exe);
            else
                autostart.Disable();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // the login entry can't be written: windows still stay fast while the app runs
        }
    }

    private static bool ManagesAutostart =>
        Environment.GetEnvironmentVariable("WINNUX_NO_AUTOSTART") != "1"
        && Environment.GetEnvironmentVariable("FLATPAK_ID") is null
        && !string.Equals(
            Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration,
            "Debug",
            StringComparison.OrdinalIgnoreCase
        );

    private static readonly DateTime StartedBinaryTime = BinaryTime();

    /// <summary>
    /// Whether the app's files were replaced since this process started (an update installed
    /// over the running copy, which Linux allows): the next window should come from a fresh
    /// process.
    /// </summary>
    public static bool BinaryReplaced() => BinaryTime() != StartedBinaryTime;

    private static DateTime BinaryTime()
    {
        try
        {
            string? core = typeof(BackgroundInstance).Assembly.Location;
            return string.IsNullOrEmpty(core) ? default : File.GetLastWriteTimeUtc(core);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }
}
