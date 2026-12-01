using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Services.Dialogs;

namespace FileSurfer.Core.Services.FileOperations.Undoable;

/// <summary>
/// Copies or moves entries between file systems (local and SFTP), resolving name clashes like
/// <see cref="TransferFilesTo"/>: replace, skip, keep both, "Let me decide for each file", and
/// merging folders. Every change goes into a journal that undo replays backwards.
/// </summary>
/// <remarks>
/// A file replaced on a local destination goes to the Recycle Bin (undo restores it); where
/// there is no Recycle Bin (SFTP) the user is asked before it is replaced for good. A moved
/// local original goes to the Recycle Bin rather than being deleted; a moved remote original is
/// deleted only after its copy was written, and undo writes it back from that copy.
/// </remarks>
public sealed class TransferAcrossFileSystems : IUndoableFileOperation
{
    private abstract record Step;

    // Written at the destination; undo deletes it.
    private sealed record Created(string Path, bool IsDir) : Step;

    // An item that was at the destination went to its Recycle Bin; undo restores it.
    private sealed record TrashedAtDestination(string Path, bool IsDir) : Step;

    // A moved original went to the source's Recycle Bin; undo restores it.
    private sealed record SourceTrashed(string Path, bool IsDir) : Step;

    // A moved original was deleted (no Recycle Bin); undo writes it back from its copy.
    private sealed record SourceDeleted(string Path, bool IsDir, string CopyPath) : Step;

    // A moved folder emptied by a merge was removed; undo recreates it.
    private sealed record SourceDirRemoved(string Path) : Step;

    private readonly IFileSystem _source;
    private readonly IFileSystem _destination;
    private readonly IFileSystemEntry[] _entries;
    private readonly string _destinationDir;
    private readonly bool _move;
    private readonly IConflictResolver? _conflicts;
    private readonly List<Step> _journal = [];
    private bool _cancelled;
    private CancellationToken _ct;
    private Dictionary<string, KeepChoice>? _decisions;
    private readonly HashSet<string> _resolved = new(StringComparer.Ordinal);

    public TransferAcrossFileSystems(
        IFileSystem source,
        IFileSystem destination,
        IFileSystemEntry[] entries,
        string destinationDir,
        bool move,
        IConflictResolver? conflicts
    )
    {
        _source = source;
        _destination = destination;
        _entries = entries;
        _destinationDir = destinationDir;
        _move = move;
        _conflicts = conflicts;
    }

    private IFileInfoProvider SrcInfo => _source.FileInfoProvider;
    private IFileInfoProvider DstInfo => _destination.FileInfoProvider;
    private IPathTools SrcPaths => SrcInfo.PathTools;
    private IPathTools DstPaths => DstInfo.PathTools;

    public Task<IResult> InvokeAsync(ProgressReporter reporter, CancellationToken ct) =>
        Task.Run<IResult>(() =>
        {
            _ct = ct;
            _cancelled = false;
            _decisions = null;
            _resolved.Clear();
            _journal.Clear();
            CountingReporter counter = new(reporter, _entries.Length);
            Result result = Result.Ok();
            foreach (IFileSystemEntry entry in _entries)
            {
                if (_cancelled || ct.IsCancellationRequested)
                    break;
                counter.ReportItem($"Transferring \"{entry.Name}\"");
                result.MergeResult(Transfer(entry.PathToEntry, entry is DirectoryEntry, entry.Name, _destinationDir));
            }
            if (ct.IsCancellationRequested)
                result.MergeResult(SimpleResult.Error("File transfer has been canceled."));
            return result;
        });

    public Task<IResult> UndoAsync(ProgressReporter reporter, CancellationToken ct) =>
        Task.Run<IResult>(() =>
        {
            _ct = ct;
            Result result = Result.Ok();
            for (int i = _journal.Count - 1; i >= 0; i--)
            {
                IResult r = Undo(_journal[i]);
                result.MergeResult(r);
                if (!r.IsOk)
                    return result; // later steps depend on this one
                _journal.RemoveAt(i);
            }
            return result;
        });

    private IResult Transfer(string source, bool isDir, string name, string destinationDir)
    {
        string target = DstPaths.Combine(destinationDir, name);
        ExistsInfo existing = DstInfo.Exists(target);
        if (!existing.AsPath)
            return Place(source, isDir, destinationDir, name);

        if (_conflicts is null)
            return SimpleResult.Error($"\"{name}\" already exists in \"{destinationDir}\". It was skipped.");
        if (isDir && existing.AsDir)
            return Merge(source, name, target);
        if (!isDir && existing.AsFile)
            return Replace(source, name, destinationDir, target);
        return SimpleResult.Error(
            $"\"{name}\" was skipped: \"{destinationDir}\" already has a {(existing.AsDir ? "folder" : "file")} with that name."
        );
    }

    private IResult Merge(string source, string name, string target)
    {
        FolderConflictChoice choice = _decisions is not null
            ? FolderConflictChoice.Merge
            : _conflicts!.ResolveFolder(new FolderConflict(name, source, target, _move));
        if (choice == FolderConflictChoice.Cancel)
        {
            _cancelled = true;
            return SimpleResult.Ok();
        }
        if (choice == FolderConflictChoice.Skip)
            return SimpleResult.Ok();

        ValueResult<DirectoryContents> contents = SrcInfo.GetPathEntries(source, includeHidden: true, includeOs: true);
        if (!contents.IsOk)
            return contents;
        Result result = Result.Ok();
        foreach (DirectoryEntryInfo dir in contents.Value.Dirs)
        {
            if (_cancelled || _ct.IsCancellationRequested)
                return result;
            result.MergeResult(Transfer(dir.PathToEntry, true, dir.Name, target));
        }
        foreach (FileEntryInfo file in contents.Value.Files)
        {
            if (_cancelled || _ct.IsCancellationRequested)
                return result;
            result.MergeResult(Transfer(file.PathToEntry, false, file.Name, target));
        }

        // A moved folder whose contents all went across is removed, as Explorer does.
        if (_move && result.IsOk && IsEmpty(source) && _source.FileIoHandler.DeleteDir(source).IsOk)
            _journal.Add(new SourceDirRemoved(source));
        return result;
    }

    private bool IsEmpty(string dir) =>
        SrcInfo.GetPathEntries(dir, includeHidden: true, includeOs: true) is { IsOk: true } r
        && r.Value.Dirs.Count == 0
        && r.Value.Files.Count == 0;

    private IResult Replace(string source, string name, string destinationDir, string target)
    {
        if (_decisions is null)
        {
            FileConflictChoice asked = _conflicts!.ResolveFile(new FileConflict(name, Side(_source, source), Side(_destination, target), _move));
            if (asked != FileConflictChoice.DecideEach)
                return Apply(asked, source, name, destinationDir, target);
            if (_conflicts.DecideEach(ScanConflicts()) is not { } decided)
            {
                _cancelled = true;
                return SimpleResult.Ok();
            }
            _decisions = new Dictionary<string, KeepChoice>(decided, StringComparer.Ordinal);
        }

        _resolved.Add(target);
        return _decisions.TryGetValue(target, out KeepChoice keep)
            ? keep switch
            {
                KeepChoice.Source => Apply(FileConflictChoice.Replace, source, name, destinationDir, target),
                KeepChoice.Both => Place(source, false, destinationDir, NumberedName(destinationDir, name)),
                _ => SimpleResult.Ok(),
            }
            : SimpleResult.Ok();
    }

    private IResult Apply(FileConflictChoice choice, string source, string name, string destinationDir, string target)
    {
        _resolved.Add(target);
        switch (choice)
        {
            case FileConflictChoice.Cancel:
                _cancelled = true;
                return SimpleResult.Ok();
            case FileConflictChoice.Skip:
                return SimpleResult.Ok();
        }

        if (_destination.IsLocal() && _destination.BinInteraction.MoveFileToTrash(target) is { IsOk: true })
            _journal.Add(new TrashedAtDestination(target, false));
        else if (!_conflicts!.ConfirmPermanentReplace(target))
            return SimpleResult.Ok();
        else if (_destination.FileIoHandler.DeleteFile(target) is { IsOk: false } deleteError)
            return deleteError;

        return Place(source, false, destinationDir, name);
    }

    // Writes one item at the destination under <paramref name="name"/>, then (for a move)
    // removes the original.
    private IResult Place(string source, bool isDir, string destinationDir, string name)
    {
        IResult written = Write(SrcInfo, _destination.FileIoHandler, source, isDir, destinationDir, name);
        if (!written.IsOk)
            return written;
        string target = DstPaths.Combine(destinationDir, name);
        _journal.Add(new Created(target, isDir));
        return _move ? RemoveOriginal(source, isDir, target) : SimpleResult.Ok();
    }

    private IResult RemoveOriginal(string source, bool isDir, string copy)
    {
        if (_source.IsLocal())
        {
            IResult trashed = isDir ? _source.BinInteraction.MoveDirToTrash(source) : _source.BinInteraction.MoveFileToTrash(source);
            if (trashed.IsOk)
            {
                _journal.Add(new SourceTrashed(source, isDir));
                return trashed;
            }
        }
        IResult deleted = isDir ? _source.FileIoHandler.DeleteDir(source) : _source.FileIoHandler.DeleteFile(source);
        if (deleted.IsOk)
            _journal.Add(new SourceDeleted(source, isDir, copy));
        return deleted;
    }

    // Copies one file or folder from one file system to another, under a given name.
    private IResult Write(IFileInfoProvider from, IFileIoHandler to, string path, bool isDir, string destinationDir, string name)
    {
        if (isDir)
        {
            ValueResult<DirTransferStream> dir = DirTransferStream.FromInfoProvider(from, path, includeHidden: true, includeOs: true);
            if (!dir.IsOk)
                return dir;
            using DirTransferStream stream = dir.Value;
            if (stream.Name != name)
                return SimpleResult.Error($"\"{stream.Name}\" can't be written as \"{name}\".");
            return to.WriteDirStreamAsync(stream, destinationDir, ProgressReporter.None, _ct).GetAwaiter().GetResult();
        }

        ValueResult<FileTransferStream> file = FileTransferStream.FromInfoProvider(from, path);
        if (!file.IsOk)
            return file;
        using FileTransferStream original = file.Value;
        using FileTransferStream named = new(name, original.Stream);
        return to.WriteFileStreamAsync(named, destinationDir, ProgressReporter.None, _ct).GetAwaiter().GetResult();
    }

    private string NumberedName(string dir, string name)
    {
        string stem = System.IO.Path.GetFileNameWithoutExtension(name);
        string ext = System.IO.Path.GetExtension(name);
        for (int n = 2; ; n++)
        {
            string candidate = $"{stem} ({n}){ext}";
            if (!DstInfo.Exists(DstPaths.Combine(dir, candidate)).AsPath)
                return candidate;
        }
    }

    // A clash's side: size and date from the file system it's on.
    private static ConflictSide Side(IFileSystem fs, string path)
    {
        if (fs.IsLocal())
            return ConflictSide.Of(path);
        IPathTools paths = fs.FileInfoProvider.PathTools;
        string name = paths.GetFileName(path);
        if (fs.FileInfoProvider.GetPathEntries(paths.GetParentDir(path), includeHidden: true, includeOs: true) is { IsOk: true } listing
            && listing.Value.Files.FirstOrDefault(f => f.Name == name) is { } entry)
            return new ConflictSide(path, entry.SizeB, entry.LastModified);
        return new ConflictSide(path, null, null);
    }

    private List<FileConflict> ScanConflicts()
    {
        List<FileConflict> found = [];
        void Visit(string source, bool isDir, string name, string destinationDir)
        {
            if (_ct.IsCancellationRequested)
                return;
            string target = DstPaths.Combine(destinationDir, name);
            ExistsInfo existing = DstInfo.Exists(target);
            if (!isDir && existing.AsFile && !_resolved.Contains(target))
                found.Add(new FileConflict(name, Side(_source, source), Side(_destination, target), _move));
            else if (isDir && existing.AsDir && SrcInfo.GetPathEntries(source, includeHidden: true, includeOs: true) is { IsOk: true } contents)
            {
                foreach (DirectoryEntryInfo dir in contents.Value.Dirs)
                    Visit(dir.PathToEntry, true, dir.Name, target);
                foreach (FileEntryInfo file in contents.Value.Files)
                    Visit(file.PathToEntry, false, file.Name, target);
            }
        }
        foreach (IFileSystemEntry entry in _entries)
            Visit(entry.PathToEntry, entry is DirectoryEntry, entry.Name, _destinationDir);
        return found;
    }

    private IResult Undo(Step step)
    {
        switch (step)
        {
            case Created c:
                return c.IsDir ? _destination.FileIoHandler.DeleteDir(c.Path) : _destination.FileIoHandler.DeleteFile(c.Path);

            case TrashedAtDestination t:
                return t.IsDir ? _destination.BinInteraction.RestoreDir(t.Path) : _destination.BinInteraction.RestoreFile(t.Path);

            case SourceTrashed s:
                return s.IsDir ? _source.BinInteraction.RestoreDir(s.Path) : _source.BinInteraction.RestoreFile(s.Path);

            case SourceDeleted d:
            {
                string backDir = SrcPaths.GetParentDir(d.Path);
                string name = SrcPaths.GetFileName(d.Path);
                if (SrcInfo.Exists(d.Path).AsPath)
                    return SimpleResult.Error($"\"{d.Path}\" already exists, so it wasn't put back.");
                return Write(DstInfo, _source.FileIoHandler, d.CopyPath, d.IsDir, backDir, name);
            }

            case SourceDirRemoved r:
                return SrcInfo.Exists(r.Path).AsDir
                    ? SimpleResult.Ok()
                    : _source.FileIoHandler.NewDirAt(SrcPaths.GetParentDir(r.Path), SrcPaths.GetFileName(r.Path));

            default:
                return SimpleResult.Ok();
        }
    }
}
