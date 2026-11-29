using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using FileSurfer.Core.Services.Dialogs;

namespace FileSurfer.Core.Services.FileOperations;

/// <summary>
/// Copies one file from <paramref name="source"/> to a new file at <paramref name="destination"/>
/// (which must not exist), reporting bytes to <paramref name="reporter"/>, pausing while it is
/// paused and stopping when <paramref name="ct"/> is cancelled. A failed or cancelled copy leaves
/// no partial destination behind.
/// </summary>
public delegate void FileCopier(
    string source,
    string destination,
    ProgressReporter reporter,
    CancellationToken ct
);

/// <summary>
/// Local copies with byte progress, pause and mid-file cancellation, for the progress dialog.
/// The per-file copy is pluggable: a stream copy (Linux) or CopyFileEx (Windows, which keeps
/// alternate data streams such as the downloaded-from-the-internet mark).
/// </summary>
public sealed class LocalCopier
{
    private const int BufferSize = 1024 * 1024;
    private const int MaxDepth = 64;

    private readonly FileCopier _copyFile;
    private readonly bool _preserveLinks;

    /// <summary>
    /// Creates a copier.
    /// </summary>
    /// <param name="copyFile">Copies a single regular file.</param>
    /// <param name="preserveLinks">
    /// Recreate symbolic links as links instead of copying what they point to (Unix file managers
    /// do this; Explorer copies the target).
    /// </param>
    public LocalCopier(FileCopier copyFile, bool preserveLinks)
    {
        _copyFile = copyFile;
        _preserveLinks = preserveLinks;
    }

    /// <summary>
    /// Gets a copier for the current OS using <see cref="StreamCopy"/>.
    /// </summary>
    public static LocalCopier ForStreams() => new(StreamCopy, preserveLinks: !OperatingSystem.IsWindows());

    /// <summary>
    /// Copies the file at <paramref name="source"/> to <paramref name="destination"/>.
    /// </summary>
    public void CopyFile(string source, string destination, ProgressReporter reporter, CancellationToken ct)
    {
        reporter.WaitIfPaused(ct);
        ct.ThrowIfCancellationRequested();
        if (_preserveLinks && new FileInfo(source).LinkTarget is { } target)
        {
            File.CreateSymbolicLink(destination, target);
            return;
        }
        _copyFile(source, destination, reporter, ct);
    }

    /// <summary>
    /// Copies the directory tree at <paramref name="source"/> to a new directory at
    /// <paramref name="destination"/>, which must not exist. On failure or cancellation the
    /// partial destination is removed (everything in it was created by this copy).
    /// </summary>
    public void CopyDirectory(string source, string destination, ProgressReporter reporter, CancellationToken ct)
    {
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException($"\"{destination}\" already exists.");

        try
        {
            CopyTree(source, destination, reporter, ct, 0);
        }
        catch
        {
            TryDelete(destination);
            throw;
        }
    }

    private void CopyTree(string source, string destination, ProgressReporter reporter, CancellationToken ct, int depth)
    {
        if (depth > MaxDepth)
            throw new IOException($"\"{source}\" is nested too deeply to copy.");

        DirectoryInfo dir = new(source);
        if (_preserveLinks && depth > 0 && dir.LinkTarget is { } target)
        {
            Directory.CreateSymbolicLink(destination, target);
            return;
        }

        Directory.CreateDirectory(destination);
        foreach (FileSystemInfo child in dir.EnumerateFileSystemInfos())
        {
            ct.ThrowIfCancellationRequested();
            string childDest = Path.Combine(destination, child.Name);
            if (child is DirectoryInfo)
                CopyTree(child.FullName, childDest, reporter, ct, depth + 1);
            else
                CopyFile(child.FullName, childDest, reporter, ct);
        }
        CopyMetadata(dir, destination, isDirectory: true);
    }

    /// <summary>
    /// Sums the sizes of the files under <paramref name="paths"/> (recursively), the byte total
    /// for the progress bar. Links that would be recreated rather than copied count as zero.
    /// Unreadable entries are skipped.
    /// </summary>
    public long MeasureBytes(IEnumerable<string> paths, CancellationToken ct)
    {
        long total = 0;
        foreach (string path in paths)
            total += Measure(path, ct, 0);
        return total;
    }

    private long Measure(string path, CancellationToken ct, int depth)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (File.Exists(path))
            {
                FileInfo file = new(path);
                return _preserveLinks && file.LinkTarget is not null ? 0 : file.Length;
            }

            DirectoryInfo dir = new(path);
            if (!dir.Exists || depth > MaxDepth || (_preserveLinks && depth > 0 && dir.LinkTarget is not null))
                return 0;

            long total = 0;
            foreach (FileSystemInfo child in dir.EnumerateFileSystemInfos())
                total += Measure(child.FullName, ct, depth + 1);
            return total;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// The portable per-file copy: a 1 MiB buffered stream copy into a newly created file, then
    /// timestamps and (on Unix) permissions.
    /// </summary>
    public static void StreamCopy(string source, string destination, ProgressReporter reporter, CancellationToken ct)
    {
        FileInfo info = new(source);
        bool created = false;
        try
        {
            using (FileStream input = new(source, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.SequentialScan,
                BufferSize = 0,
            }))
            using (FileStream output = new(destination, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 0,
                PreallocationSize = info.Length,
            }))
            {
                created = true;
                byte[] buffer = new byte[BufferSize];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    reporter.WaitIfPaused(ct);
                    ct.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    reporter.AddBytes(read);
                }
            }
            CopyMetadata(info, destination, isDirectory: false);
        }
        catch
        {
            if (created)
                TryDelete(destination);
            throw;
        }
    }

    private static void CopyMetadata(FileSystemInfo source, string destination, bool isDirectory)
    {
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                if (isDirectory)
                    Directory.SetLastWriteTimeUtc(destination, source.LastWriteTimeUtc);
                else
                    File.SetLastWriteTimeUtc(destination, source.LastWriteTimeUtc);
                File.SetUnixFileMode(destination, source.UnixFileMode);
                return;
            }

            if (isDirectory)
                Directory.SetLastWriteTimeUtc(destination, source.LastWriteTimeUtc);
            else
            {
                File.SetLastWriteTimeUtc(destination, source.LastWriteTimeUtc);
                File.SetAttributes(destination, source.Attributes & ~FileAttributes.ReparsePoint);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The data was copied; metadata is best effort (e.g. FAT has no permissions).
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path) && new DirectoryInfo(path).LinkTarget is null)
                Directory.Delete(path, true);
            else if (File.Exists(path) || new FileInfo(path).LinkTarget is not null)
                File.Delete(path);
        }
        catch (Exception)
        {
            // Best effort; the original error is what gets reported.
        }
    }
}
