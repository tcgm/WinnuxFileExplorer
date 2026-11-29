using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileSurfer.Core.Models;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// Restores entries from trash directories laid out per the freedesktop.org Trash specification
/// (https://specifications.freedesktop.org/trash-spec/latest/).
/// </summary>
/// <remarks>
/// Each trash directory holds <c>files/NAME</c> and a matching <c>info/NAME.trashinfo</c>:
/// <code>
/// [Trash Info]
/// Path=/home/user/My%20File.txt
/// DeletionDate=2026-11-28T17:46:00
/// </code>
/// In the home trash <c>Path</c> is absolute; in a per-volume trash (<c>$topdir/.Trash/$uid</c> or
/// <c>$topdir/.Trash-$uid</c>) it is relative to <c>$topdir</c>.
/// </remarks>
public static class FreedesktopTrash
{
    private const string InfoExtension = ".trashinfo";

    /// <summary>
    /// A trash directory and, for per-volume trashes, the volume's top directory.
    /// </summary>
    public sealed record TrashDir(string Path, string? TopDir);

    /// <summary>
    /// A trashed entry: where it lives in the trash and where it came from.
    /// </summary>
    public sealed record TrashItem(
        string FilesPath,
        string InfoPath,
        string OriginalPath,
        DateTime DeletionDate
    );

    /// <summary>
    /// Gets the user's home trash directory: <c>$XDG_DATA_HOME/Trash</c>, defaulting to
    /// <c>~/.local/share/Trash</c>.
    /// </summary>
    public static string HomeTrashDir()
    {
        string? dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrWhiteSpace(dataHome) || !Path.IsPathRooted(dataHome))
            dataHome = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local",
                "share"
            );

        return Path.Combine(dataHome, "Trash");
    }

    /// <summary>
    /// Enumerates the trash directories that may hold <paramref name="originalPath"/>: the home
    /// trash, then per-volume trashes found in its ancestor directories.
    /// </summary>
    public static IEnumerable<TrashDir> CandidateDirs(
        string originalPath,
        string homeTrashDir,
        int? uid
    )
    {
        yield return new TrashDir(homeTrashDir, null);
        if (uid is null)
            yield break;

        string uidText = uid.Value.ToString(CultureInfo.InvariantCulture);
        for (
            string? dir = Path.GetDirectoryName(originalPath);
            !string.IsNullOrEmpty(dir);
            dir = Path.GetDirectoryName(dir)
        )
        {
            string shared = Path.Combine(dir, ".Trash", uidText);
            if (Directory.Exists(shared))
                yield return new TrashDir(shared, dir);

            string personal = Path.Combine(dir, $".Trash-{uidText}");
            if (Directory.Exists(personal))
                yield return new TrashDir(personal, dir);
        }
    }

    /// <summary>
    /// Finds the most recently trashed entry whose original location is
    /// <paramref name="originalPath"/>.
    /// </summary>
    public static TrashItem? FindNewest(string originalPath, IEnumerable<TrashDir> trashDirs)
    {
        string wanted = LocalPathTools.NormalizePath(originalPath);
        TrashItem? newest = null;

        foreach (TrashDir trash in trashDirs)
        {
            string infoDir = Path.Combine(trash.Path, "info");
            if (!Directory.Exists(infoDir))
                continue;

            IEnumerable<string> infoFiles;
            try
            {
                infoFiles = Directory.EnumerateFiles(infoDir, "*" + InfoExtension);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (string infoPath in infoFiles)
            {
                if (ReadInfo(infoPath, trash) is not { } item)
                    continue;

                if (!LocalPathTools.PathsAreEqualNormalized(wanted, LocalPathTools.NormalizePath(item.OriginalPath)))
                    continue;

                if (newest is null || item.DeletionDate > newest.DeletionDate)
                    newest = item;
            }
        }
        return newest;
    }

    /// <summary>
    /// Parses one <c>.trashinfo</c> file; <see langword="null"/> if it is malformed or its trashed
    /// entry is missing.
    /// </summary>
    public static TrashItem? ReadInfo(string infoPath, TrashDir trash)
    {
        string? pathValue = null;
        DateTime deletion = DateTime.MinValue;
        try
        {
            bool inSection = false;
            foreach (string raw in File.ReadLines(infoPath))
            {
                string line = raw.Trim();
                if (line.StartsWith('['))
                {
                    inSection = line == "[Trash Info]";
                    continue;
                }
                if (!inSection)
                    continue;

                if (line.StartsWith("Path=", StringComparison.Ordinal))
                    pathValue = Uri.UnescapeDataString(line["Path=".Length..]);
                else if (line.StartsWith("DeletionDate=", StringComparison.Ordinal))
                    _ = DateTime.TryParse(
                        line["DeletionDate=".Length..],
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeLocal,
                        out deletion
                    );
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (string.IsNullOrEmpty(pathValue))
            return null;

        string originalPath = Path.IsPathRooted(pathValue) || trash.TopDir is null
            ? pathValue
            : Path.Combine(trash.TopDir, pathValue);

        string name = Path.GetFileName(infoPath)[..^InfoExtension.Length];
        string filesPath = Path.Combine(trash.Path, "files", name);
        if (!File.Exists(filesPath) && !Directory.Exists(filesPath))
            return null;

        return new TrashItem(filesPath, infoPath, originalPath, deletion);
    }

    /// <summary>
    /// Moves <paramref name="item"/> back to its original location and removes its info file.
    /// Refuses to overwrite anything already at the original location.
    /// </summary>
    public static IResult Restore(TrashItem item)
    {
        string target = item.OriginalPath;
        if (File.Exists(target) || Directory.Exists(target))
            return SimpleResult.Error($"Cannot restore: \"{target}\" already exists.");

        try
        {
            if (Path.GetDirectoryName(target) is { Length: > 0 } parent)
                Directory.CreateDirectory(parent);

            if (Directory.Exists(item.FilesPath))
                MoveDirectory(item.FilesPath, target);
            else
                File.Move(item.FilesPath, target); // copies across filesystems when needed

            File.Delete(item.InfoPath);
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    private static void MoveDirectory(string source, string target)
    {
        try
        {
            Directory.Move(source, target);
        }
        catch (IOException) when (Directory.Exists(source) && !Directory.Exists(target))
        {
            // Home trash on another filesystem than the original location (EXDEV).
            Microsoft.VisualBasic.FileIO.FileSystem.CopyDirectory(source, target, false);
            Directory.Delete(source, true);
        }
    }

    /// <summary>
    /// Enumerates every trash directory of the user: the home trash, plus per-volume trashes at
    /// the top of each mounted filesystem (from <c>/proc/self/mounts</c>).
    /// </summary>
    public static IEnumerable<TrashDir> AllDirs(string homeTrashDir, int? uid)
    {
        yield return new TrashDir(homeTrashDir, null);
        if (uid is null)
            yield break;

        string uidText = uid.Value.ToString(CultureInfo.InvariantCulture);
        foreach (string mount in MountPoints())
        {
            string shared = Path.Combine(mount, ".Trash", uidText);
            if (Directory.Exists(shared))
                yield return new TrashDir(shared, mount);

            string personal = Path.Combine(mount, $".Trash-{uidText}");
            if (Directory.Exists(personal))
                yield return new TrashDir(personal, mount);
        }
    }

    private static IEnumerable<string> MountPoints()
    {
        string[] lines;
        try
        {
            lines = File.ReadAllLines("/proc/self/mounts");
        }
        catch (Exception)
        {
            yield break;
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string line in lines)
        {
            string[] fields = line.Split(' ');
            if (fields.Length < 2)
                continue;

            // Spaces etc. in mount points are octal-escaped, e.g. "\040".
            string mount = UnescapeMountField(fields[1]);
            if (mount.StartsWith('/') && seen.Add(mount))
                yield return mount;
        }
    }

    /// <summary>
    /// Decodes the octal escapes (<c>\040</c> for a space...) used in <c>/proc/self/mounts</c>.
    /// </summary>
    public static string UnescapeMountField(string field)
    {
        if (!field.Contains('\\'))
            return field;

        System.Text.StringBuilder sb = new(field.Length);
        for (int i = 0; i < field.Length; i++)
        {
            if (field[i] == '\\' && IsOctal(field, i + 1))
            {
                sb.Append((char)Convert.ToInt32(field.Substring(i + 1, 3), 8));
                i += 3;
            }
            else
                sb.Append(field[i]);
        }
        return sb.ToString();
    }

    private static bool IsOctal(string s, int start) =>
        start + 3 <= s.Length && s.Substring(start, 3).All(c => c is >= '0' and <= '7');

    /// <summary>
    /// Lists every entry in <paramref name="trashDirs"/>, newest first.
    /// </summary>
    public static List<TrashItem> ListAll(IEnumerable<TrashDir> trashDirs)
    {
        List<TrashItem> items = new();
        foreach (TrashDir trash in trashDirs)
        {
            string infoDir = Path.Combine(trash.Path, "info");
            if (!Directory.Exists(infoDir))
                continue;

            try
            {
                foreach (string infoPath in Directory.EnumerateFiles(infoDir, "*" + InfoExtension))
                    if (ReadInfo(infoPath, trash) is { } item)
                        items.Add(item);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unreadable trash directory: skip it.
            }
        }
        items.Sort((a, b) => b.DeletionDate.CompareTo(a.DeletionDate));
        return items;
    }

    /// <summary>
    /// Rebuilds the <see cref="TrashItem"/> for a trashed entry from its location in
    /// <c>$trash/files/</c>.
    /// </summary>
    public static TrashItem ForFilesPath(string filesPath, string originalPath, DateTime deletedAt)
    {
        string trashDir = Path.GetDirectoryName(Path.GetDirectoryName(filesPath)!)!;
        string infoPath = Path.Combine(trashDir, "info", Path.GetFileName(filesPath) + InfoExtension);
        return new TrashItem(filesPath, infoPath, originalPath, deletedAt);
    }

    /// <summary>
    /// Deletes <paramref name="item"/> and its info file permanently.
    /// </summary>
    public static IResult Purge(TrashItem item)
    {
        try
        {
            if (Directory.Exists(item.FilesPath) && !IsSymlink(item.FilesPath))
                Directory.Delete(item.FilesPath, true);
            else if (File.Exists(item.FilesPath) || IsSymlink(item.FilesPath))
                File.Delete(item.FilesPath);

            if (File.Exists(item.InfoPath))
                File.Delete(item.InfoPath);
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    private static bool IsSymlink(string path) => new FileInfo(path).LinkTarget is not null;

    /// <summary>
    /// Reads the real user id from <c>/proc/self/status</c>; <see langword="null"/> when
    /// unavailable (e.g. not on Linux).
    /// </summary>
    public static int? CurrentUid()
    {
        try
        {
            foreach (string line in File.ReadLines("/proc/self/status"))
                if (line.StartsWith("Uid:", StringComparison.Ordinal))
                {
                    string[] parts = line.Split(
                        (char[])['\t', ' '],
                        StringSplitOptions.RemoveEmptyEntries
                    );
                    return parts.Length > 1 && int.TryParse(parts[1], CultureInfo.InvariantCulture, out int uid)
                        ? uid
                        : null;
                }
        }
        catch (Exception)
        {
            // Not Linux or /proc unavailable.
        }
        return null;
    }
}
