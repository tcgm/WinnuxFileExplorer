using System;
using System.Collections.Generic;
using System.IO;

namespace FileSurfer.Core;

/// <summary>
/// Interprets command-line arguments the way desktop launchers pass them to a file manager
/// (<c>Exec=winnuxexplorer %F</c>, "Show in folder" from browsers, xdg-open on a directory).
/// </summary>
public static class StartupArgs
{
    /// <summary>
    /// Picks the directory to open from <paramref name="args"/>.
    /// </summary>
    /// <param name="args">
    /// Raw arguments: directory paths, file paths or <c>file://</c> URIs. Unrecognized or missing
    /// entries are skipped.
    /// </param>
    /// <param name="dirExists">Directory existence check.</param>
    /// <param name="fileExists">File existence check.</param>
    /// <returns>
    /// The first argument that names an existing directory, or the parent directory of the first
    /// argument naming an existing file; <see langword="null"/> when no argument is usable.
    /// </returns>
    /// <remarks>
    /// Only one directory is opened until multiple windows are supported.
    /// </remarks>
    public static string? ResolveInitialDirectory(
        IReadOnlyList<string>? args,
        Func<string, bool> dirExists,
        Func<string, bool> fileExists
    )
    {
        if (args is null)
            return null;

        foreach (string arg in args)
        {
            if (ToLocalPath(arg) is not { } path)
                continue;

            if (dirExists(path))
                return path;

            if (fileExists(path) && Path.GetDirectoryName(path) is { Length: > 0 } parent)
                return parent;
        }
        return null;
    }

    /// <summary>
    /// Turns a path or <c>file://</c> URI into a local path; <see langword="null"/> for anything
    /// else (other URI schemes, blanks).
    /// </summary>
    public static string? ToLocalPath(string arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
            return null;

        if (!arg.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            return arg;

        return Uri.TryCreate(arg, UriKind.Absolute, out Uri? uri) && uri.IsFile
            ? uri.LocalPath
            : null;
    }
}
