using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using FileSurfer.Core.Services.Dialogs;
using SharpCompress.Common;
using SharpCompress.Writers;

namespace FileSurfer.Core.Services.FileOperations;

/// <summary>
/// Archive formats that can be created (Windows 11's "Compress to" backported). SharpCompress
/// can't write tar.xz or tar.zst, so those are only read.
/// </summary>
public enum ArchiveFormat
{
    Zip,
    SevenZip,
    Tar,
    TarGz,
    TarBz2,
}

/// <summary>
/// Names and extensions of <see cref="ArchiveFormat"/>s.
/// </summary>
public static class ArchiveFormats
{
    /// <summary>
    /// Gets the formats in menu order.
    /// </summary>
    public static IReadOnlyList<ArchiveFormat> All { get; } = Enum.GetValues<ArchiveFormat>();

    public static string Extension(ArchiveFormat format) =>
        format switch
        {
            ArchiveFormat.Zip => ".zip",
            ArchiveFormat.SevenZip => ".7z",
            ArchiveFormat.Tar => ".tar",
            ArchiveFormat.TarGz => ".tar.gz",
            _ => ".tar.bz2",
        };

    /// <summary>
    /// Gets the menu text ("ZIP file", "7z file", ...).
    /// </summary>
    public static string Label(ArchiveFormat format) =>
        format switch
        {
            ArchiveFormat.Zip => "ZIP file",
            ArchiveFormat.SevenZip => "7z file",
            ArchiveFormat.Tar => "TAR file",
            ArchiveFormat.TarGz => "TAR.GZ file",
            _ => "TAR.BZ2 file",
        };
}

/// <summary>
/// Writes an archive of files and folders, one file at a time (so a large tree doesn't keep
/// thousands of files open), reporting bytes, honouring pause and cancellation. The archive is
/// created new and removed again if anything fails.
/// </summary>
public static class ArchiveWriter
{
    /// <summary>
    /// Creates <paramref name="archivePath"/> (which must not exist) from <paramref name="paths"/>.
    /// Each item is stored under its own name; folders keep their structure, including empty
    /// sub-folders.
    /// </summary>
    public static void Create(
        IReadOnlyList<string> paths,
        string archivePath,
        ArchiveFormat format,
        ProgressReporter reporter,
        CancellationToken ct
    )
    {
        List<(string Source, string EntryName, bool IsDirectory)> items = Collect(paths, ct);
        reporter.BeginBytes(items.Where(i => !i.IsDirectory).Sum(i => SafeLength(i.Source)));
        reporter.EnablePause();

        bool created = false;
        try
        {
            using FileStream output = new(archivePath, FileMode.CreateNew, FileAccess.ReadWrite);
            created = true;
            using (IWriter writer = OpenWriter(output, format))
            {
                foreach ((string source, string entryName, bool isDirectory) in items)
                {
                    reporter.WaitIfPaused(ct);
                    ct.ThrowIfCancellationRequested();
                    if (isDirectory)
                    {
                        if (format != ArchiveFormat.SevenZip)
                            writer.WriteDirectory(entryName, Directory.GetLastWriteTime(source));
                        continue;
                    }

                    reporter.ReportIndeterminate($"Compressing: \"{Path.GetFileName(source)}\"");
                    using FileStream input = new(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using ProgressStream progress = new(input, reporter, ct);
                    writer.Write(entryName, progress, File.GetLastWriteTime(source));
                }
            }
        }
        catch
        {
            if (created)
            {
                try
                {
                    File.Delete(archivePath);
                }
                catch (Exception)
                {
                    // Best effort.
                }
            }
            throw;
        }
    }

    private static IWriter OpenWriter(Stream output, ArchiveFormat format) =>
        format switch
        {
            ArchiveFormat.Zip => WriterFactory.OpenWriter(output, ArchiveType.Zip, new WriterOptions(CompressionType.Deflate)),
            ArchiveFormat.SevenZip => WriterFactory.OpenWriter(output, ArchiveType.SevenZip, new WriterOptions(CompressionType.LZMA2)),
            ArchiveFormat.Tar => WriterFactory.OpenWriter(output, ArchiveType.Tar, new WriterOptions(CompressionType.None)),
            ArchiveFormat.TarGz => WriterFactory.OpenWriter(output, ArchiveType.Tar, new WriterOptions(CompressionType.GZip)),
            _ => WriterFactory.OpenWriter(output, ArchiveType.Tar, new WriterOptions(CompressionType.BZip2)),
        };

    // Files and folders to store, with their names inside the archive ('/' separated).
    private static List<(string, string, bool)> Collect(IReadOnlyList<string> paths, CancellationToken ct)
    {
        List<(string, string, bool)> items = new();
        foreach (string path in paths)
        {
            string trimmed = Path.TrimEndingDirectorySeparator(path);
            string parent = Path.GetDirectoryName(trimmed) ?? trimmed;
            if (File.Exists(trimmed))
            {
                items.Add((trimmed, Path.GetFileName(trimmed), false));
                continue;
            }
            if (!Directory.Exists(trimmed))
                continue;

            items.Add((trimmed, Path.GetFileName(trimmed), true));
            EnumerationOptions options = new()
            {
                RecurseSubdirectories = true,
                AttributesToSkip = 0,
                IgnoreInaccessible = false,
                ReturnSpecialDirectories = false,
            };
            foreach (FileSystemInfo info in new DirectoryInfo(trimmed).EnumerateFileSystemInfos("*", options))
            {
                ct.ThrowIfCancellationRequested();
                string name = Path.GetRelativePath(parent, info.FullName).Replace('\\', '/');
                items.Add((info.FullName, name, info is DirectoryInfo));
            }
        }
        return items;
    }

    private static long SafeLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    // A read-only stream that reports bytes and checks pause/cancel per read.
    private sealed class ProgressStream(Stream inner, ProgressReporter reporter, CancellationToken ct) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            reporter.WaitIfPaused(ct);
            ct.ThrowIfCancellationRequested();
            int read = inner.Read(buffer, offset, count);
            reporter.AddBytes(read);
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void Flush() { }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
