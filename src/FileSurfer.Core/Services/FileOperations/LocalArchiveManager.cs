using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Services.Dialogs;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers.Zip;

namespace FileSurfer.Core.Services.FileOperations;

/// <summary>
/// Handles archive detection, creation, and extraction for local file-system entries using
/// <see cref="SharpCompress"/> readers and writers.
/// </summary>
public class LocalArchiveManager : IArchiveManager
{
    private sealed record ArchiveType(
        string Extension,
        Func<Stream, Task<IAsyncReader>>? FactoryFn
    );

    /// <summary>
    /// Gets the default extension used when creating new archives.
    /// </summary>
    public const string ArchiveTypeExtension = ".zip";
    private static readonly ExtractionOptions ExtractionOptions = new()
    {
        ExtractFullPath = true,
        Overwrite = true,
    };
    private static readonly IReadOnlyList<ArchiveType> SupportedFormats =
    [
        new(".zip", null),
        new(".rar", null),
        new(
            ".7z",
            async stream =>
                await (await SevenZipArchive.OpenAsyncArchive(stream)).ExtractAllEntriesAsync()
        ),
        new(".gzip", null),
        new(".tar.gz", null),
        new(".tar.bz2", null),
        new(".tar.xz", null),
        new(".tar.zst", null),
        new(".tgz", null),
        new(".tbz2", null),
        new(".txz", null),
        new(".tar", null),
        new(".gz", null),
    ];

    private readonly IFileInfoProvider _fileInfoProvider;
    private readonly IFileIoHandler _fileIoHandler;

    /// <summary>
    /// Initializes a local archive manager with file metadata and file I/O services.
    /// </summary>
    /// <param name="fileInfoProvider">
    /// File information provider used for name availability checks and path-entry queries.
    /// </param>
    /// <param name="fileIoHandler">
    /// File I/O handler used for cleanup operations such as deleting failed archive outputs.
    /// </param>
    public LocalArchiveManager(IFileInfoProvider fileInfoProvider, IFileIoHandler fileIoHandler)
    {
        _fileInfoProvider = fileInfoProvider;
        _fileIoHandler = fileIoHandler;
    }

    private static async Task<IAsyncReader> GetReader(Stream stream, ArchiveType archiveType) =>
        archiveType.FactoryFn is not null
            ? await archiveType.FactoryFn(stream)
            : await ReaderFactory.OpenAsyncReader(stream);

    public bool IsArchived(string filePath) => GetArchiveExtension(filePath) is not null;

    private static ArchiveType? GetArchiveExtension(string filePath)
    {
        filePath = LocalPathTools.NormalizePath(filePath);
        foreach (ArchiveType type in SupportedFormats)
            if (filePath.EndsWith(type.Extension, LocalPathTools.Comparison))
                return type;

        return null;
    }

    public Task<IResult> ArchiveEntriesAsync(
        IList<IFileSystemEntry> entries,
        string destinationDir,
        string archiveName,
        ProgressReporter reporter,
        CancellationToken ct
    ) => ArchiveEntriesAsync(entries, destinationDir, archiveName, ArchiveFormat.Zip, reporter, ct);

    public async Task<IResult> ArchiveEntriesAsync(
        IList<IFileSystemEntry> entries,
        string destinationDir,
        string archiveName,
        ArchiveFormat format,
        ProgressReporter reporter,
        CancellationToken ct
    )
    {
        string name = await FileNameGenerator.GetAvailableNameAsync(
            _fileInfoProvider,
            destinationDir,
            archiveName + ArchiveFormats.Extension(format)
        );
        string archivePath = LocalPathTools.Combine(destinationDir, name);
        string[] paths = entries.Select(e => e.PathToEntry).ToArray();

        try
        {
            await Task.Run(() => ArchiveWriter.Create(paths, archivePath, format, reporter, ct), ct);
            return SimpleResult.Ok();
        }
        catch (OperationCanceledException)
        {
            return SimpleResult.Error("Archivation has been cancelled.");
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    // Returns the number of entries skipped because a file or folder of that name existed
    // (only when keepExisting).
    private static async Task<int> ExtractInternal(
        string archivePath,
        string extractTo,
        ArchiveType archiveType,
        ProgressReporter reporter,
        CancellationToken ct,
        bool keepExisting = false
    )
    {
        IndeterminateReporter rep = new(reporter);

        Directory.CreateDirectory(extractTo);
        await using Stream stream = File.OpenRead(archivePath);
        await using IAsyncReader reader = await GetReader(stream, archiveType);

        int skipped = 0;
        while (await reader.MoveToNextEntryAsync(ct))
        {
            ct.ThrowIfCancellationRequested();
            if (reader.Entry.Key is string key)
            {
                rep.ReportItem($"Extracting: \"{LocalPathTools.GetFileName(key)}\"");
                if (keepExisting && !reader.Entry.IsDirectory && WouldReplace(extractTo, key))
                {
                    skipped++;
                    continue;
                }
            }

            await reader
                .WriteEntryToDirectoryAsync(extractTo, ExtractionOptions, ct)
                .ConfigureAwait(false);
        }
        return skipped;
    }

    // Whether extracting the entry `key` into `extractTo` would land on an existing entry.
    internal static bool WouldReplace(string extractTo, string key)
    {
        string target = Path.GetFullPath(Path.Combine(extractTo, key.Replace('\\', '/').TrimStart('/')));
        return File.Exists(target) || Directory.Exists(target) || new FileInfo(target).LinkTarget is not null;
    }

    public string ExtractFolderName(string archivePath)
    {
        string name = LocalPathTools.GetFileName(archivePath);
        return GetArchiveExtension(archivePath) is { } type && name.Length > type.Extension.Length
            ? name[..^type.Extension.Length]
            : Path.GetFileNameWithoutExtension(name);
    }

    public async Task<IResult> ExtractArchiveToAsync(
        string archivePath,
        string extractTo,
        ProgressReporter reporter,
        CancellationToken ct
    )
    {
        if (GetArchiveExtension(archivePath) is not ArchiveType archiveType)
            return SimpleResult.Error($"\"{archivePath}\" is not an archive.");
        if (File.Exists(extractTo))
            return SimpleResult.Error($"\"{extractTo}\" is a file, not a folder.");

        bool created = !Directory.Exists(extractTo);
        try
        {
            int skipped = await ExtractInternal(archivePath, extractTo, archiveType, reporter, ct, keepExisting: true);
            return skipped == 0
                ? SimpleResult.Ok()
                : SimpleResult.Error(
                    $"{skipped} item{(skipped == 1 ? " was" : "s were")} not extracted because "
                        + $"{(skipped == 1 ? "it" : "they")} already exist in \"{extractTo}\"."
                );
        }
        catch (Exception ex)
        {
            // Never remove a folder that was there before: it may hold the user's files.
            if (created)
                _ = _fileIoHandler.DeleteDir(extractTo);
            return ex is OperationCanceledException
                ? SimpleResult.Error("Extraction has been canceled.")
                : SimpleResult.Error(ex.Message);
        }
    }

    public async Task<IResult> ExtractArchiveAsync(
        string archivePath,
        string destinationPath,
        ProgressReporter reporter,
        CancellationToken ct
    )
    {
        if (GetArchiveExtension(archivePath) is not ArchiveType archiveType)
            return SimpleResult.Error($"\"{archivePath}\" is not an archive.");

        string archiveName = LocalPathTools.GetFileName(archivePath);
        string extractName = await FileNameGenerator.GetAvailableNameAsync(
            _fileInfoProvider,
            destinationPath,
            archiveName[..^archiveType.Extension.Length]
        );
        string extractTo = Path.Combine(destinationPath, extractName);

        try
        {
            await ExtractInternal(archivePath, extractTo, archiveType, reporter, ct);
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            _ = _fileIoHandler.DeleteDir(extractTo);
            return ex is OperationCanceledException
                ? SimpleResult.Error("Extraction has been canceled.")
                : SimpleResult.Error(ex.Message);
        }
    }
}
