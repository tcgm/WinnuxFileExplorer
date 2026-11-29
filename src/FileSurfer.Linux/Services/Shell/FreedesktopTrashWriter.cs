using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileSurfer.Core.Models;
using Mono.Unix.Native;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// Moves entries to the trash per the freedesktop.org Trash specification, replacing trash-cli's
/// <c>trash-put</c>. Entries are only ever renamed into a trash on their own filesystem:
/// <list type="bullet">
/// <item>the home trash, when the entry is on the same device as it;</item>
/// <item>otherwise <c>$topdir/.Trash/$uid</c> if <c>$topdir/.Trash</c> is a real (not symlinked)
/// sticky directory, else <c>$topdir/.Trash-$uid</c>.</item>
/// </list>
/// Data is never copied across filesystems; when no trash on the entry's volume is usable the
/// call fails and the entry is left in place.
/// </summary>
public static class FreedesktopTrashWriter
{
    private const int StickyBit = 0x200;

    /// <summary>
    /// Moves <paramref name="path"/> to the appropriate trash.
    /// </summary>
    /// <param name="path">File or directory to trash.</param>
    /// <param name="homeTrashDir">The user's home trash (<c>$XDG_DATA_HOME/Trash</c>).</param>
    /// <param name="uid">The user's id, for per-volume trash directories.</param>
    public static IResult Trash(string path, string homeTrashDir, int uid) =>
        Trash(path, homeTrashDir, uid, DateTime.Now);

    public static IResult Trash(string path, string homeTrashDir, int uid, DateTime now)
    {
        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Device(fullPath) is not { } device)
            return SimpleResult.Error($"\"{path}\" doesn't exist.");
        if (fullPath == "/" || IsInside(fullPath, homeTrashDir))
            return SimpleResult.Error($"\"{path}\" can't be moved to the trash.");

        string? trashDir;
        string? topDir = null;
        if (Device(ExistingAncestor(homeTrashDir)) == device)
            trashDir = homeTrashDir;
        else
        {
            topDir = TopDirOf(fullPath, device);
            trashDir = VolumeTrashDir(topDir, uid);
            if (trashDir is null)
                return SimpleResult.Error(
                    $"\"{Path.GetFileName(fullPath)}\" can't be moved to the trash: its drive has no usable trash folder."
                );
        }

        try
        {
            string filesDir = Path.Combine(trashDir, "files");
            string infoDir = Path.Combine(trashDir, "info");
            CreatePrivateDirectory(trashDir);
            CreatePrivateDirectory(filesDir);
            CreatePrivateDirectory(infoDir);

            // The spec's Path is absolute for the home trash and relative to $topdir otherwise.
            string recordedPath = topDir is null ? fullPath : Path.GetRelativePath(topDir, fullPath);
            string info =
                "[Trash Info]\n"
                + $"Path={EscapePath(recordedPath)}\n"
                + $"DeletionDate={now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)}\n";

            (string name, string infoPath) = ReserveName(infoDir, filesDir, Path.GetFileName(fullPath), info);
            try
            {
                string target = Path.Combine(filesDir, name);
                if (Directory.Exists(fullPath) && !IsSymlink(fullPath))
                    Directory.Move(fullPath, target);
                else
                    File.Move(fullPath, target);
            }
            catch
            {
                File.Delete(infoPath); // nothing was trashed
                throw;
            }
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    // Creates NAME.trashinfo exclusively (so two trash operations can't pick the same name) for
    // the first NAME that is free in both files/ and info/.
    private static (string Name, string InfoPath) ReserveName(string infoDir, string filesDir, string name, string info)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        string ext = Path.GetExtension(name);
        if (stem.Length == 0) // ".bashrc"
        {
            stem = name;
            ext = string.Empty;
        }

        for (int n = 1; ; n++)
        {
            string candidate = n == 1 ? name : $"{stem}.{n}{ext}";
            string infoPath = Path.Combine(infoDir, candidate + ".trashinfo");
            string filesPath = Path.Combine(filesDir, candidate);
            if (File.Exists(filesPath) || Directory.Exists(filesPath) || IsSymlink(filesPath))
                continue;
            try
            {
                using FileStream stream = new(infoPath, FileMode.CreateNew, FileAccess.Write);
                byte[] bytes = Encoding.UTF8.GetBytes(info);
                stream.Write(bytes, 0, bytes.Length);
                return (candidate, infoPath);
            }
            catch (IOException) when (File.Exists(infoPath))
            {
                // Taken (possibly by a concurrent trash operation): try the next name.
            }
        }
    }

    // $topdir/.Trash/$uid when $topdir/.Trash is a real sticky directory, else $topdir/.Trash-$uid;
    // null when neither can be used.
    private static string? VolumeTrashDir(string topDir, int uid)
    {
        string uidText = uid.ToString(CultureInfo.InvariantCulture);
        string shared = Path.Combine(topDir, ".Trash");
        if (
            Syscall.lstat(shared, out Stat sharedStat) == 0
            && (sharedStat.st_mode & FilePermissions.S_IFMT) == FilePermissions.S_IFDIR
            && ((int)sharedStat.st_mode & StickyBit) != 0
        )
        {
            string mine = Path.Combine(shared, uidText);
            try
            {
                CreatePrivateDirectory(mine);
                return mine;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Fall through to .Trash-$uid.
            }
        }

        string personal = Path.Combine(topDir, $".Trash-{uidText}");
        try
        {
            if (IsSymlink(personal))
                return null;
            CreatePrivateDirectory(personal);
            return personal;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Gets the top directory of the filesystem holding <paramref name="path"/>: the highest
    /// ancestor still on the same device.
    /// </summary>
    public static string TopDirOf(string path, ulong device)
    {
        string top = Path.GetDirectoryName(path) ?? "/";
        while (Path.GetDirectoryName(top) is { } parent && Device(parent) == device)
            top = parent;
        return top;
    }

    /// <summary>
    /// Percent-encodes a path for a .trashinfo <c>Path=</c> line, keeping the slashes.
    /// </summary>
    public static string EscapePath(string path) =>
        string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    private static void CreatePrivateDirectory(string dir)
    {
        if (Directory.Exists(dir))
            return;
        Directory.CreateDirectory(dir);
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static ulong? Device(string path) =>
        Syscall.lstat(path, out Stat stat) == 0 ? stat.st_dev : null;

    private static string ExistingAncestor(string path)
    {
        string? dir = path;
        while (dir is not null && Syscall.lstat(dir, out _) != 0)
            dir = Path.GetDirectoryName(dir);
        return dir ?? "/";
    }

    private static bool IsSymlink(string path) =>
        Syscall.lstat(path, out Stat stat) == 0 && (stat.st_mode & FilePermissions.S_IFMT) == FilePermissions.S_IFLNK;

    private static bool IsInside(string path, string dir)
    {
        string normalized = Path.TrimEndingDirectorySeparator(dir);
        return path == normalized || path.StartsWith(normalized + "/", StringComparison.Ordinal);
    }
}
