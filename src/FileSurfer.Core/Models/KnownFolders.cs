using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace FileSurfer.Core.Models;

/// <summary>
/// Folders .NET has no <see cref="Environment.SpecialFolder"/> for, resolved the platform's way:
/// the shell's known folders on Windows, <c>user-dirs.dirs</c> (xdg-user-dirs) on Linux.
/// </summary>
public static class KnownFolders
{
    /// <summary>
    /// Gets the user's Downloads folder (wherever they moved it), falling back to
    /// <c>~/Downloads</c>.
    /// </summary>
    public static string Downloads
    {
        get
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string fallback = Path.Combine(home, "Downloads");
            if (OperatingSystem.IsWindows())
                return WindowsKnownFolder(new Guid("374DE290-123F-4565-9164-39C4925E467B")) ?? fallback;

            return XdgUserDirs.Load()?.GetValueOrDefault("XDG_DOWNLOAD_DIR") ?? fallback;
        }
    }

    /// <summary>
    /// The user's config folder (<c>$XDG_CONFIG_HOME</c>, else <c>~/.config</c>). Inside a
    /// Flatpak, <c>XDG_CONFIG_HOME</c> is the sandbox's own folder, so the host's
    /// <c>~/.config</c> (reachable through the host filesystem) is used: the desktop's settings
    /// and the user's folders live there.
    /// </summary>
    public static string ConfigHome
    {
        get
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
            return Environment.GetEnvironmentVariable("FLATPAK_ID") is not { Length: > 0 }
                && Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
                ? xdg
                : Path.Combine(home, ".config");
        }
    }

    private static string? WindowsKnownFolder(Guid id)
    {
        try
        {
            if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out IntPtr path) != 0)
                return null;
            try
            {
                return Marshal.PtrToStringUni(path);
            }
            finally
            {
                Marshal.FreeCoTaskMem(path);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath
    );
}

/// <summary>
/// Parses xdg-user-dirs' <c>user-dirs.dirs</c>: lines of <c>XDG_xxx_DIR="$HOME/yyy"</c>, where
/// the value is either an absolute path or relative to <c>$HOME</c>.
/// </summary>
public static class XdgUserDirs
{
    /// <summary>
    /// Reads the user's <c>user-dirs.dirs</c>; null when there is none or it can't be read.
    /// </summary>
    public static IReadOnlyDictionary<string, string>? Load()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
        try
        {
            string file = Path.Combine(KnownFolders.ConfigHome, "user-dirs.dirs");
            return File.Exists(file) ? Parse(File.ReadAllText(file), home) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static IReadOnlyDictionary<string, string> Parse(string text, string home)
    {
        Dictionary<string, string> dirs = new(StringComparer.Ordinal);
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;

            int eq = line.IndexOf('=');
            if (eq <= 0)
                continue;

            string key = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim();
            if (value.Length < 2 || value[0] != '"' || value[^1] != '"')
                continue;

            value = value[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal);
            if (value.StartsWith("$HOME", StringComparison.Ordinal))
                value = home + value["$HOME".Length..];
            else if (!value.StartsWith('/'))
                continue; // the spec allows only $HOME-relative or absolute paths

            // "$HOME/" alone means the feature is disabled (points at home itself).
            string trimmed = value.TrimEnd('/');
            if (trimmed.Length == 0 || trimmed == home.TrimEnd('/'))
                continue;
            dirs[key] = trimmed;
        }
        return dirs;
    }
}
