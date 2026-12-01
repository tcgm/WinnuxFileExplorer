using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Core.Services.VersionControl;

namespace FileSurfer.Core.Models;

/// <summary>
/// Explorer's "compressed folders": a .zip opened like a folder, read-only. Paths are the zip's
/// local path followed by the path inside it ("/home/me/photos.zip/2024/a.jpg"). Files can be
/// opened (from a temporary copy) and copied out; changing the archive is left to Extract and
/// Compress.
/// </summary>
public sealed class ZipFileSystem : IFileSystem
{
    private const string ReadOnlyMessage =
        "Compressed folders open read-only. Extract the archive to change its contents.";

    private readonly LocalFileSystem _local;

    public ZipFileSystem(LocalFileSystem local)
    {
        _local = local;
        FileInfoProvider = new ZipInfoProvider(local.LocalFileInfoProvider);
        FileIoHandler = new ReadOnlyIo();
    }

    /// <summary>
    /// Gets whether <paramref name="path"/> is a .zip file that can be browsed.
    /// </summary>
    public static bool IsBrowsableArchive(string path) =>
        path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && File.Exists(path);

    /// <summary>
    /// Splits a path into the zip file and the path inside it (with '/' separators, "" for the
    /// archive's root). Null when no part of the path is a .zip file.
    /// </summary>
    public static (string Zip, string Inner)? Split(string path)
    {
        string normalized = path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        int start = 0;
        while (start <= normalized.Length)
        {
            int next = normalized.IndexOf(Path.DirectorySeparatorChar, start);
            string prefix = next < 0 ? normalized : normalized[..next];
            if (prefix.Length > 0 && IsBrowsableArchive(prefix))
            {
                string inner = next < 0 ? string.Empty : normalized[(next + 1)..];
                return (prefix, inner.Replace(Path.DirectorySeparatorChar, '/').Trim('/'));
            }
            if (next < 0)
                break;
            start = next + 1;
        }
        return null;
    }

    /// <summary>
    /// Extracts a file inside an archive to a temporary folder (for opening it), returning the
    /// copy's path.
    /// </summary>
    public static ValueResult<string> ExtractForOpening(string path)
    {
        if (Split(path) is not var (zip, inner) || inner.Length == 0)
            return ValueResult<string>.Error($"\"{path}\" isn't a file in a compressed folder.");
        try
        {
            using ZipArchive archive = ZipFile.OpenRead(zip);
            if (archive.GetEntry(inner) is not { } entry)
                return ValueResult<string>.Error($"\"{inner}\" isn't in \"{Path.GetFileName(zip)}\".");
            string dir = Path.Combine(Path.GetTempPath(), "winnux-zip", Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, Path.GetFileName(inner));
            entry.ExtractToFile(target, overwrite: false);
            return ValueResult<string>.Ok(target);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return ValueResult<string>.Error(ex.Message);
        }
    }

    public IFileInfoProvider FileInfoProvider { get; }
    public IIconProvider IconProvider => _local.IconProvider;
    public IArchiveManager ArchiveManager => _local.ArchiveManager;
    public IFileIoHandler FileIoHandler { get; }
    public IBinInteraction BinInteraction => _local.BinInteraction;
    public IFileProperties FileProperties => _local.FileProperties;
    public IShellHandler ShellHandler => _local.LocalShellHandler;
    public IGitIntegration GitIntegration => _local.GitIntegration;

    public bool IsReady() => true;

    public bool IsLocal() => false;

    public string GetLabel() => "compressed folder";

    public void Dispose() { }

    private sealed class ZipInfoProvider(ILocalFileInfoProvider local) : IFileInfoProvider
    {
        // The last archive read, by path and modification time, so browsing doesn't re-read
        // the central directory on every click.
        private (string Zip, DateTime Modified, IReadOnlyList<(string Name, long Size, DateTime Modified)> Entries)? _cache;
        private readonly object _lock = new();

        public IPathTools PathTools => LocalPathTools.Instance;

        public string? GetTypeName(string extension) => local.GetTypeName(extension);

        public bool IsLinkedToDirectory(string linkPath, [NotNullWhen(true)] out string? directory)
        {
            directory = null;
            return false;
        }

        private IReadOnlyList<(string Name, long Size, DateTime Modified)>? Entries(string zip)
        {
            DateTime modified = File.GetLastWriteTimeUtc(zip);
            lock (_lock)
            {
                if (_cache is { } c && c.Zip == zip && c.Modified == modified)
                    return c.Entries;
            }
            try
            {
                using ZipArchive archive = ZipFile.OpenRead(zip);
                List<(string, long, DateTime)> entries = archive.Entries
                    .Select(e => (e.FullName.Replace('\\', '/'), e.Length, e.LastWriteTime.LocalDateTime))
                    .ToList();
                lock (_lock)
                    _cache = (zip, modified, entries);
                return entries;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        public ValueResult<DirectoryContents> GetPathEntries(string path, bool includeHidden, bool includeOs)
        {
            if (Split(path) is not var (zip, inner))
                return local.GetPathEntries(path, includeHidden, includeOs);
            if (Entries(zip) is not { } entries)
                return ValueResult<DirectoryContents>.Error($"\"{Path.GetFileName(zip)}\" can't be read as a compressed folder.");

            string prefix = inner.Length == 0 ? string.Empty : inner + "/";
            string folderPath = inner.Length == 0 ? zip : Path.Combine(zip, inner.Replace('/', Path.DirectorySeparatorChar));
            Dictionary<string, DateTime> dirs = new(StringComparer.Ordinal);
            List<FileEntryInfo> files = [];
            foreach ((string name, long size, DateTime modified) in entries)
            {
                if (!name.StartsWith(prefix, StringComparison.Ordinal) || name.Length == prefix.Length)
                    continue;
                string rest = name[prefix.Length..];
                int slash = rest.IndexOf('/');
                if (slash >= 0)
                {
                    // A folder, listed explicitly ("a/") or implied by a file inside it.
                    string dir = rest[..slash];
                    if (!dirs.TryGetValue(dir, out DateTime known) || modified > known)
                        dirs[dir] = modified;
                }
                else
                {
                    string full = Path.Combine(folderPath, rest);
                    files.Add(new FileEntryInfo(full, rest, Path.GetExtension(rest), size, modified, modified.ToUniversalTime()));
                }
            }
            return ValueResult<DirectoryContents>.Ok(new DirectoryContents
            {
                Dirs = dirs.Select(d => new DirectoryEntryInfo(Path.Combine(folderPath, d.Key), d.Key, d.Value, d.Value.ToUniversalTime())).ToList(),
                Files = files,
            });
        }

        public Task<ValueResult<DirectoryContents>> GetPathEntriesAsync(string path, bool includeHidden, bool includeOs, CancellationToken ct) =>
            Task.Run(() => GetPathEntries(path, includeHidden, includeOs), ct);

        // A copy of the entry in a temporary file that deletes itself when closed, so copying
        // out of large archives doesn't hold the whole file in memory.
        public ValueResult<Stream> GetFileStream(string path)
        {
            if (Split(path) is not var (zip, inner))
                return local.GetFileStream(path);
            try
            {
                using ZipArchive archive = ZipFile.OpenRead(zip);
                if (archive.GetEntry(inner) is not { } entry)
                    return ValueResult<Stream>.Error($"\"{inner}\" isn't in \"{Path.GetFileName(zip)}\".");
                string temp = Path.Combine(Path.GetTempPath(), "winnux-zip-" + Guid.NewGuid().ToString("N"));
                FileStream copy = new(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
                using (Stream source = entry.Open())
                    source.CopyTo(copy);
                copy.Position = 0;
                return ValueResult<Stream>.Ok(copy);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return ValueResult<Stream>.Error(ex.Message);
            }
        }

        public DateTime? GetFileLastWriteUtc(string filePath) =>
            Split(filePath) is var (zip, _) ? File.GetLastWriteTimeUtc(zip) : local.GetFileLastWriteUtc(filePath);

        public Task<DateTime?> GetFileLastWriteUtcAsync(string filePath) => Task.FromResult(GetFileLastWriteUtc(filePath));

        // The archive's own time, so the folder refreshes if the zip is replaced.
        public DateTime? GetDirLastWriteUtc(string dirPath) =>
            Split(dirPath) is var (zip, _) ? File.GetLastWriteTimeUtc(zip) : local.GetDirLastWriteUtc(dirPath);

        public Task<DateTime?> GetDirLastWriteUtcAsync(string dirPath) => Task.FromResult(GetDirLastWriteUtc(dirPath));

        public bool IsHidden(string path, bool isDirectory) => false;

        public string GetRoot() => local.GetRoot();

        public ExistsInfo Exists(string path)
        {
            if (Split(path) is not var (zip, inner))
                return local.Exists(path);
            if (inner.Length == 0)
                return ExistsInfo.ExistsAsDirectory();
            if (Entries(zip) is not { } entries)
                return ExistsInfo.DoesNotExist();
            if (entries.Any(e => e.Name == inner))
                return ExistsInfo.ExistsAsFile();
            return entries.Any(e => e.Name.StartsWith(inner + "/", StringComparison.Ordinal))
                ? ExistsInfo.ExistsAsDirectory()
                : ExistsInfo.DoesNotExist();
        }

        public Task<ExistsInfo> ExistsAsync(string path) => Task.Run(() => Exists(path));

        public DriveEntryInfo[] GetDrives() => local.GetDrives();

        public IEnumerable<string> GetSpecialFolders() => local.GetSpecialFolders();

        public IEnumerable<string> GetRecentFiles() => [];
    }

    private sealed class ReadOnlyIo : IFileIoHandler
    {
        private static IResult Refused() => SimpleResult.Error(ReadOnlyMessage);

        public IResult NewFileAt(string dirPath, string fileName) => Refused();
        public IResult NewDirAt(string dirPath, string dirName) => Refused();
        public IResult RenameFileAt(string filePath, string newName) => Refused();
        public IResult RenameDirAt(string dirPath, string newName) => Refused();
        public IResult MoveFileTo(string filePath, string destinationDir) => Refused();
        public IResult MoveDirTo(string dirPath, string destinationDir) => Refused();
        public IResult CopyFileTo(string filePath, string destinationDir) => Refused();
        public IResult CopyDirTo(string dirPath, string destinationDir) => Refused();
        public IResult DuplicateFile(string filePath, string copyName) => Refused();
        public IResult DuplicateDir(string dirPath, string copyName) => Refused();
        public IResult DeleteFile(string filePath) => Refused();
        public IResult DeleteDir(string dirPath) => Refused();

        public Task<IResult> WriteFileStreamAsync(FileTransferStream fileStream, string dirPath, ProgressReporter reporter, CancellationToken ct, bool overwrite = false) =>
            Task.FromResult(Refused());

        public Task<IResult> WriteDirStreamAsync(DirTransferStream dirStream, string dirPath, ProgressReporter reporter, CancellationToken ct) =>
            Task.FromResult(Refused());
    }
}
