using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Windows.Services.Shell;

/// <summary>
/// Reads and manages the Recycle Bin's own files: each deleted entry is a pair in
/// <c>&lt;drive&gt;\$Recycle.Bin\&lt;user SID&gt;\</c> — <c>$Rxxxxxx.ext</c> holds the content and
/// <c>$Ixxxxxx.ext</c> its metadata (original path, size, deletion time).
/// </summary>
public static class RecycleBinFiles
{
    /// <summary>
    /// Parsed <c>$I</c> metadata.
    /// </summary>
    public sealed record Info(string OriginalPath, long Size, DateTime DeletedAtUtc);

    /// <summary>
    /// Parses a <c>$I</c> file. Version 1 (Vista–8.1) stores the path in a fixed 520-byte field
    /// at offset 24; version 2 (Windows 10+) stores its length (in UTF-16 chars, including the
    /// terminating NUL) at offset 24 and the path from offset 28.
    /// </summary>
    /// <returns>The metadata, or <see langword="null"/> if the data isn't a valid $I file.</returns>
    public static Info? ParseInfo(byte[] data)
    {
        if (data.Length < 24)
            return null;

        long version = BitConverter.ToInt64(data, 0);
        long size = BitConverter.ToInt64(data, 8);
        long fileTime = BitConverter.ToInt64(data, 16);
        DateTime deleted;
        try
        {
            deleted = DateTime.FromFileTimeUtc(fileTime);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }

        string? path = version switch
        {
            1 when data.Length >= 24 + 2 => ReadUtf16(data, 24, Math.Min(520, data.Length - 24)),
            2 when data.Length >= 28 => ReadUtf16(
                data,
                28,
                Math.Min(BitConverter.ToInt32(data, 24) * 2, data.Length - 28)
            ),
            _ => null,
        };
        return string.IsNullOrEmpty(path) ? null : new Info(path, size, deleted);
    }

    private static string ReadUtf16(byte[] data, int offset, int byteCount)
    {
        string text = Encoding.Unicode.GetString(data, offset, Math.Max(0, byteCount));
        int nul = text.IndexOf('\0');
        return nul < 0 ? text : text[..nul];
    }

    /// <summary>
    /// Builds the bytes of a version-2 <c>$I</c> file (used by tests).
    /// </summary>
    public static byte[] CreateInfoV2(string originalPath, long size, DateTime deletedAtUtc)
    {
        byte[] path = Encoding.Unicode.GetBytes(originalPath + "\0");
        byte[] data = new byte[28 + path.Length];
        BitConverter.GetBytes(2L).CopyTo(data, 0);
        BitConverter.GetBytes(size).CopyTo(data, 8);
        BitConverter.GetBytes(deletedAtUtc.ToFileTimeUtc()).CopyTo(data, 16);
        BitConverter.GetBytes(path.Length / 2).CopyTo(data, 24);
        path.CopyTo(data, 28);
        return data;
    }

    /// <summary>
    /// Lists the entries in the given per-user Recycle Bin folders.
    /// </summary>
    public static List<TrashedItem> List(IEnumerable<string> binDirs)
    {
        List<TrashedItem> items = new();
        foreach (string binDir in binDirs)
        {
            IEnumerable<string> infoFiles;
            try
            {
                infoFiles = Directory.EnumerateFiles(binDir, "$I*");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (string infoPath in infoFiles)
            {
                string itemPath = Path.Combine(binDir, "$R" + Path.GetFileName(infoPath)[2..]);
                bool isDir = Directory.Exists(itemPath);
                if (!isDir && !File.Exists(itemPath))
                    continue;

                Info? info;
                try
                {
                    info = ParseInfo(File.ReadAllBytes(infoPath));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                if (info is null)
                    continue;

                items.Add(
                    new TrashedItem(
                        itemPath,
                        Path.GetFileName(info.OriginalPath.TrimEnd('\\')),
                        info.OriginalPath,
                        info.DeletedAtUtc.ToLocalTime(),
                        isDir
                    )
                );
            }
        }
        items.Sort((a, b) => b.DeletedAt.CompareTo(a.DeletedAt));
        return items;
    }

    private static string InfoPathFor(string itemPath) =>
        Path.Combine(Path.GetDirectoryName(itemPath)!, "$I" + Path.GetFileName(itemPath)[2..]);

    /// <summary>
    /// Moves an entry back to its original path and removes its metadata. Refuses to overwrite.
    /// </summary>
    /// <summary>
    /// Moves an item into <paramref name="binDir"/> the way Windows does (a <c>$R</c> item with
    /// a <c>$I</c> record of where it came from), for paths the shell's delete can't handle
    /// (longer than MAX_PATH). Explorer's Recycle Bin shows and restores it like any other.
    /// </summary>
    public static IResult SendToBin(string path, bool isDirectory, string binDir)
    {
        if (!Directory.Exists(binDir))
            return SimpleResult.Error($"The Recycle Bin folder for \"{Path.GetPathRoot(path)}\" was not found.");

        string ext = Path.GetExtension(path.TrimEnd('\\'));
        string id;
        do
            id = RandomId();
        while (File.Exists(Path.Combine(binDir, "$I" + id + ext)) || Path.Exists(Path.Combine(binDir, "$R" + id + ext)));
        string infoPath = Path.Combine(binDir, "$I" + id + ext);
        string itemPath = Path.Combine(binDir, "$R" + id + ext);

        try
        {
            long size = isDirectory ? DirectorySize(path) : new FileInfo(path).Length;
            File.WriteAllBytes(infoPath, CreateInfoV2(Path.GetFullPath(path), size, DateTime.UtcNow));
            try
            {
                if (isDirectory)
                    Directory.Move(path, itemPath);
                else
                    File.Move(path, itemPath);
            }
            catch
            {
                File.Delete(infoPath);
                throw;
            }
            return SimpleResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    private static string RandomId()
    {
        const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        Span<char> id = stackalloc char[6];
        for (int i = 0; i < id.Length; i++)
            id[i] = chars[System.Security.Cryptography.RandomNumberGenerator.GetInt32(chars.Length)];
        return new string(id);
    }

    private static long DirectorySize(string dir)
    {
        long total = 0;
        foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            try
            {
                total += new FileInfo(file).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // size is informational only
            }
        }
        return total;
    }

    public static IResult Restore(TrashedItem item)
    {
        if (File.Exists(item.OriginalPath) || Directory.Exists(item.OriginalPath))
            return SimpleResult.Error($"Cannot restore: \"{item.OriginalPath}\" already exists.");

        try
        {
            if (Path.GetDirectoryName(item.OriginalPath) is { Length: > 0 } parent)
                Directory.CreateDirectory(parent);

            if (item.IsDirectory)
                Directory.Move(item.ItemPath, item.OriginalPath);
            else
                File.Move(item.ItemPath, item.OriginalPath);

            File.Delete(InfoPathFor(item.ItemPath));
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    /// <summary>
    /// Deletes an entry and its metadata permanently.
    /// </summary>
    public static IResult Purge(TrashedItem item)
    {
        try
        {
            if (item.IsDirectory && Directory.Exists(item.ItemPath))
                Directory.Delete(item.ItemPath, true);
            else if (File.Exists(item.ItemPath))
                File.Delete(item.ItemPath);

            string info = InfoPathFor(item.ItemPath);
            if (File.Exists(info))
                File.Delete(info);
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }
}
