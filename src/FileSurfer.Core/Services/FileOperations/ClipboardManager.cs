using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using FileSurfer.Core.Extensions;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations.Undoable;

namespace FileSurfer.Core.Services.FileOperations;

using OpResult = ValueResult<IUndoableFileOperation?>;

/// <summary>
/// Coordinates FileSurfer clipboard behavior across internal selection state and the operating
/// system clipboard, including cross-file-system paste workflows for files, directories, text, and images.
/// </summary>
public class ClipboardManager : IClipboardManager
{
    private enum PasteType
    {
        Copy,
        Cut,
    }

    private const string ImageExtension = ".png";
    private const string TextExtension = ".txt";
    private static readonly OpResult CutSameDirectoryResult = OpResult.Error(
        "Cannot move files to the same directory."
    );

    private readonly IOsClipboardProxy _osClipboard;
    private readonly IFileSystem _localFs;

    private IFileSystem? _originFs;
    private string? _originPath;
    private readonly List<IFileSystemEntry> _programClipboard = [];
    private PasteType _pasteType = PasteType.Copy;

    public bool IsCut
    {
        get
        {
            lock (_stateLock)
                return _pasteType == PasteType.Cut;
        }
    }

    // Guards the clipboard fields above. Pastes run concurrently (fire-and-forget commands), so
    // each paste works from an immutable snapshot taken under this lock, and a finished cut only
    // clears the clipboard if nothing replaced it meanwhile (_clipboardVersion is unchanged).
    private readonly object _stateLock = new();
    private int _clipboardVersion;

    private sealed record ClipboardSnapshot(
        IFileSystem OriginFs,
        string? OriginPath,
        IFileSystemEntry[] Entries,
        PasteType PasteType,
        int Version
    );

    /// <summary>
    /// Initializes a clipboard manager that bridges FileSurfer clipboard operations with platform
    /// clipboard and storage-provider services.
    /// </summary>
    /// <param name="osClipboard">
    /// Platform clipboard used for text, file, and bitmap clipboard interactions.
    /// </param>
    /// <param name="localFs">
    /// Local file-system services used when clipboard contents originate from or are mapped to local paths.
    /// </param>
    public ClipboardManager(IOsClipboardProxy osClipboard, IFileSystem localFs)
    {
        _osClipboard = osClipboard;
        _localFs = localFs;
    }

    public async Task<IFileSystemEntry[]> GetLocalEntriesAsync()
    {
        if (await _osClipboard.TryGetFilesAsync() is { Length: > 0 } osFiles)
            return osFiles;

        lock (_stateLock)
            return _originFs is not null && _originFs.IsLocal()
                ? _programClipboard.ToArray()
                : [];
    }

    public async Task<IResult> CopyPathToFileAsync(string filePath) =>
        await _osClipboard.SetTextAsync(filePath);

    private async Task<IResult> SetClipboardInternal(
        IFileSystemEntry[] entries,
        Location location,
        PasteType pasteType
    )
    {
        IResult result = location.FileSystem.IsLocal()
            ? await _osClipboard.CopyToOsClipboardAsync(entries, pasteType == PasteType.Cut)
            : await _osClipboard.ClearAsync();

        lock (_stateLock)
        {
            _clipboardVersion++;
            _programClipboard.Clear();
            if (!result.IsOk)
            {
                _originFs = null;
                _originPath = null;
                return result;
            }

            _pasteType = pasteType;
            _originFs = location.FileSystem;
            _originPath = location.Path;
            _programClipboard.AddRange(entries);
        }
        return SimpleResult.Ok();
    }

    public Task<IResult> CutAsync(IFileSystemEntry[] selectedFiles, Location currentLocation) =>
        SetClipboardInternal(selectedFiles, currentLocation, PasteType.Cut);

    public Task<IResult> CopyAsync(IFileSystemEntry[] selectedFiles, Location currentLocation) =>
        SetClipboardInternal(selectedFiles, currentLocation, PasteType.Copy);

    private static async Task<OpResult> SaveImageToPath(Location destination, Bitmap bitmap)
    {
        string imgName = await FileNameGenerator.GetAvailableNameAsync(
            destination.FileSystem.FileInfoProvider,
            destination.Path,
            FileSurferSettings.NewImageName + ImageExtension
        );
        try
        {
            MemoryStream stream = new();
            bitmap.Save(stream);
            stream.Position = 0;

            using FileTransferStream fileStream = new(imgName, stream);
            IResult result = await destination.FileSystem.FileIoHandler.WriteFileStreamAsync(
                fileStream,
                destination.Path,
                ProgressReporter.None,
                CancellationToken.None
            );
            return result.IsOk ? OpResult.Ok(null) : OpResult.Error(result);
        }
        catch (Exception ex)
        {
            return OpResult.Error(ex.Message);
        }
        finally
        {
            bitmap.Dispose();
        }
    }

    private static async Task<OpResult> SaveTextToPath(Location destination, string text)
    {
        string textName = await FileNameGenerator.GetAvailableNameAsync(
            destination.FileSystem.FileInfoProvider,
            destination.Path,
            FileSurferSettings.NewTextFileName + TextExtension
        );
        try
        {
            MemoryStream stream = new(Encoding.UTF8.GetBytes(text));
            using FileTransferStream fileStream = new(textName, stream);
            IResult result = await destination.FileSystem.FileIoHandler.WriteFileStreamAsync(
                fileStream,
                destination.Path,
                ProgressReporter.None,
                CancellationToken.None
            );
            return result.IsOk ? OpResult.Ok(null) : OpResult.Error(result);
        }
        catch (Exception ex)
        {
            return OpResult.Error(ex.Message);
        }
    }

    private static string? DetermineBaseLocation(IReadOnlyList<IFileSystemEntry> entries)
    {
        if (entries.Count == 0)
            throw new UnreachableException();

        string basePath = LocalPathTools.NormalizePath(
            LocalPathTools.GetParentDir(entries[0].PathToEntry)
        );
        return entries.All(entry =>
            LocalPathTools.PathsAreEqualNormalized(
                basePath,
                LocalPathTools.NormalizePath(LocalPathTools.GetParentDir(entry.PathToEntry))
            )
        )
            ? basePath
            : null;
    }

    private static bool CompareClipboards(
        IFileSystemEntry[] osItems,
        List<IFileSystemEntry> programItems
    )
    {
        if (osItems.Length != programItems.Count)
            return false;

        HashSet<string> files = programItems
            .OfType<FileEntry>()
            .Select(file => LocalPathTools.NormalizePath(file.PathToEntry))
            .ToHashSet();
        HashSet<string> directories = programItems
            .OfType<DirectoryEntry>()
            .Select(directory => LocalPathTools.NormalizePath(directory.PathToEntry))
            .ToHashSet();

        foreach (IFileSystemEntry e in osItems.OfType<FileEntry>())
            if (!files.Contains(LocalPathTools.NormalizePath(e.PathToEntry)))
                return false;

        foreach (IFileSystemEntry e in osItems.OfType<DirectoryEntry>())
            if (!directories.Contains(LocalPathTools.NormalizePath(e.PathToEntry)))
                return false;

        return true;
    }

    /// <param name="conflicts">
    /// Decides name conflicts (Replace / Skip, merge folders) for local copies and moves; without
    /// it, conflicting entries are skipped.
    /// </param>
    public async Task<OpResult> PasteAsync(
        Location destination,
        ProgressReporter reporter,
        CancellationToken ct,
        IConflictResolver? conflicts = null
    )
    {
        // Files first: other file managers (Nautilus, Dolphin, Explorer) put the copied paths on
        // the clipboard as text as well, and pasting those must paste the files, not a text file.
        IFileSystemEntry[]? osFiles = await _osClipboard.TryGetFilesAsync();
        if (osFiles is { Length: > 0 })
        {
            // Files another app cut are moved, as that app expects.
            bool externalCut = await _osClipboard.TryGetIsCutAsync() == true;
            lock (_stateLock)
                if (!CompareClipboards(osFiles, _programClipboard))
                {
                    _clipboardVersion++;
                    _pasteType = externalCut ? PasteType.Cut : PasteType.Copy;
                    _programClipboard.Clear();
                    _programClipboard.AddRange(osFiles);
                    _originFs = _localFs;
                    _originPath = DetermineBaseLocation(osFiles);
                }
        }
        else
        {
            if (await _osClipboard.TryGetBitmapAsync() is Bitmap bitmap)
                return await SaveImageToPath(destination, bitmap);

            if (await _osClipboard.TryGetTextAsync() is string text)
                return await SaveTextToPath(destination, text);
        }

        ClipboardSnapshot? snapshot;
        lock (_stateLock)
            snapshot =
                _originFs is null || _programClipboard.Count == 0
                    ? null
                    : new ClipboardSnapshot(
                        _originFs,
                        _originPath,
                        _programClipboard.ToArray(),
                        _pasteType,
                        _clipboardVersion
                    );

        if (snapshot is null)
            return OpResult.Error("Clipboard is empty.");

        return await PasteInternalAsync(snapshot, destination, reporter, ct, conflicts);
    }

    private async Task<OpResult> PasteInternalAsync(
        ClipboardSnapshot clip,
        Location destination,
        ProgressReporter reporter,
        CancellationToken ct,
        IConflictResolver? conflicts
    )
    {
        bool fsIsSame = destination.FileSystem.IsSame(clip.OriginFs);
        bool destIsSame =
            fsIsSame
            && clip.OriginPath is not null
            && destination.FileSystem.FileInfoProvider.PathTools.PathsAreEqual(
                destination.Path,
                clip.OriginPath
            );

        OpResult result = clip.PasteType switch
        {
            PasteType.Copy when destIsSame => await DuplicateSameFs(clip, destination, reporter, ct),
            PasteType.Copy when fsIsSame => await CopySameFs(clip, destination, reporter, ct, conflicts),
            PasteType.Copy => await UploadFiles(clip, destination, reporter, ct),
            PasteType.Cut when destIsSame => CutSameDirectoryResult,
            PasteType.Cut when fsIsSame => await MoveSameFs(clip, destination, reporter, ct, conflicts),
            PasteType.Cut => await UploadAndDelete(clip, destination, reporter, ct),
            _ => throw new UnreachableException(),
        };

        if (result.IsOk && clip.PasteType is PasteType.Cut)
        {
            bool cleared = false;
            lock (_stateLock)
                if (_clipboardVersion == clip.Version)
                {
                    _clipboardVersion++;
                    _programClipboard.Clear();
                    _originFs = null;
                    _originPath = null;
                    cleared = true;
                }

            if (cleared)
                _ = await _osClipboard.ClearAsync();
        }
        return result;
    }

    private static ValueResult<FileTransferStream> ToFileTransferStream(
        IFileSystemEntry e,
        IFileInfoProvider infoProvider
    ) => FileTransferStream.FromInfoProvider(infoProvider, e.PathToEntry);

    private static ValueResult<DirTransferStream> ToDirTransferStream(
        IFileSystemEntry e,
        IFileInfoProvider infoProvider,
        bool includeHidden,
        bool includeOs
    ) => DirTransferStream.FromInfoProvider(infoProvider, e.PathToEntry, includeHidden, includeOs);

    private static ValueResult<(FileTransferStream[], DirTransferStream[])> GetStreams(
        ClipboardSnapshot clip
    )
    {
        bool includeHidden = FileSurferSettings.ShowHiddenFiles;
        bool includeOs = FileSurferSettings.ShowProtectedFiles;
        IFileInfoProvider infoProvider = clip.OriginFs.FileInfoProvider;

        List<ValueResult<FileTransferStream>> fileResults = clip.Entries
            .Where(e => e is FileEntry)
            .Select(e => ToFileTransferStream(e, infoProvider))
            .ToList();

        List<ValueResult<DirTransferStream>> dirResults = clip.Entries
            .Where(e => e is DirectoryEntry)
            .Select(e => ToDirTransferStream(e, infoProvider, includeHidden, includeOs))
            .ToList();

        IResult? errResult = fileResults
            .Cast<IResult>()
            .Concat(dirResults)
            .FirstOrDefault(r => !r.IsOk);

        if (errResult is not null)
        {
            foreach (ValueResult<FileTransferStream> r in fileResults.Where(r => r.IsOk))
                r.Value.Dispose();
            foreach (ValueResult<DirTransferStream> r in dirResults.Where(r => r.IsOk))
                r.Value.Dispose();

            return ValueResult<(FileTransferStream[], DirTransferStream[])>.Error(errResult);
        }
        return (
            fileResults.Select(r => r.Value).ToArray(),
            dirResults.Select(r => r.Value).ToArray()
        ).OkResult();
    }

    private static async Task<OpResult> UploadAndDelete(
        ClipboardSnapshot clip,
        Location destination,
        ProgressReporter reporter,
        CancellationToken ct
    )
    {
        OpResult result = await UploadFiles(clip, destination, reporter, ct);
        if (!result.IsOk)
            return result;

        IFileIoHandler f = clip.OriginFs.FileIoHandler;
        foreach (IFileSystemEntry e in clip.Entries)
        {
            IResult r = e is FileEntry ? f.DeleteFile(e.PathToEntry) : f.DeleteDir(e.PathToEntry);
            if (!r.IsOk)
                return OpResult.Error(r);
        }

        return OpResult.Ok(null);
    }

    private static async Task<OpResult> UploadFiles(
        ClipboardSnapshot clip,
        Location destination,
        ProgressReporter reporter,
        CancellationToken ct
    )
    {
        var streamsR = await Task.Run(() => GetStreams(clip));
        if (!streamsR.IsOk)
            return OpResult.Error(streamsR);

        (FileTransferStream[] files, DirTransferStream[] dirs) = streamsR.Value;

        IResult result = await UploadAll(files, dirs, destination, reporter, ct);
        foreach (IDisposable d in files.Cast<IDisposable>().Concat(dirs))
            d.Dispose();

        return result.IsOk ? OpResult.Ok(null) : OpResult.Error(result);
    }

    private static async Task<IResult> UploadAll(
        FileTransferStream[] files,
        DirTransferStream[] dirs,
        Location destination,
        ProgressReporter reporter,
        CancellationToken ct
    )
    {
        CountingReporter rep = new(reporter, files.Length + dirs.Length);
        IFileIoHandler f = destination.FileSystem.FileIoHandler;

        foreach (FileTransferStream file in files)
        {
            rep.ReportItem($"Transferring file: \"{file.Name}\"");
            IResult r = await f.WriteFileStreamAsync(
                file,
                destination.Path,
                ProgressReporter.None,
                ct
            );
            if (!r.IsOk)
                return r;
        }
        foreach (DirTransferStream dir in dirs)
        {
            rep.ReportItem($"Writing directory: \"{dir.Name}\"");
            IResult r = await f.WriteDirStreamAsync(dir, destination.Path, reporter, ct);
            if (!r.IsOk)
                return r;
        }

        return SimpleResult.Ok();
    }

    private static async Task<OpResult> CopySameFs(
        ClipboardSnapshot clip,
        Location destination,
        ProgressReporter reporter,
        CancellationToken ct,
        IConflictResolver? conflicts
    )
    {
        CopyFilesTo op = new(
            destination.FileSystem.FileInfoProvider,
            destination.FileSystem.FileIoHandler,
            clip.Entries,
            destination.Path,
            destination.FileSystem.IsLocal() ? conflicts : null,
            destination.FileSystem.BinInteraction
        );

        IResult result = await op.InvokeAsync(reporter, ct);
        return result.IsOk ? OpResult.Ok(op) : OpResult.Error(result);
    }

    private static async Task<OpResult> MoveSameFs(
        ClipboardSnapshot clip,
        Location destination,
        ProgressReporter reporter,
        CancellationToken ct,
        IConflictResolver? conflicts
    )
    {
        MoveFilesTo op = new(
            destination.FileSystem.FileInfoProvider,
            destination.FileSystem.FileIoHandler,
            clip.Entries,
            destination.Path,
            destination.FileSystem.IsLocal() ? conflicts : null,
            destination.FileSystem.BinInteraction
        );

        IResult result = await op.InvokeAsync(reporter, ct);
        return result.IsOk ? OpResult.Ok(op) : OpResult.Error(result);
    }

    private static async Task<OpResult> DuplicateSameFs(
        ClipboardSnapshot clip,
        Location currentLocation,
        ProgressReporter reporter,
        CancellationToken ct
    )
    {
        IFileInfoProvider f = currentLocation.FileSystem.FileInfoProvider;

        string[] copyNames = clip.Entries
            .Select(entry => FileNameGenerator.GetCopyName(f, currentLocation.Path, entry))
            .ToArray();

        DuplicateFiles op = new(
            f.PathTools,
            currentLocation.FileSystem.FileIoHandler,
            clip.Entries,
            copyNames
        );

        IResult result = await op.InvokeAsync(reporter, ct);
        return result.IsOk ? OpResult.Ok(op) : OpResult.Error(result);
    }
}
