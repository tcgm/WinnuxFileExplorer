using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Core.Services.FileOperations.Undoable;

/// <summary>
/// Copies or moves entries into a folder, resolving name conflicts like Explorer when given an
/// <see cref="IConflictResolver"/>: a file can replace one of the same name (the old file goes
/// to the Recycle Bin, so undo brings it back) or be skipped, and a folder can be merged into
/// one of the same name. Without a resolver, conflicting entries are skipped with an error.
/// </summary>
/// <remarks>
/// Every change is written to a journal (created, moved, trashed, emptied source folder
/// removed) and undo replays it backwards, so undo never removes data the operation didn't put
/// there and restores what it replaced.
/// </remarks>
public abstract class TransferFilesTo : UndoableFileOperation
{
    private abstract record Step;

    private sealed record Created(string Path, bool IsDir) : Step;

    private sealed record Moved(string From, string To, bool IsDir) : Step;

    private sealed record Trashed(string Path, bool IsDir) : Step;

    private sealed record RemovedEmptyDir(string Path) : Step;

    private readonly IFileInfoProvider _infoProvider;
    private readonly IPathTools _pathTools;
    private readonly string _destinationDir;
    private readonly bool _move;
    private readonly IConflictResolver? _conflicts;
    private readonly IBinInteraction? _bin;
    private readonly List<Step>[] _journal;
    private bool _cancelled;

    private protected TransferFilesTo(
        IFileInfoProvider infoProvider,
        IFileIoHandler fileIoHandler,
        IFileSystemEntry[] entries,
        string destinationDir,
        bool move,
        IConflictResolver? conflicts,
        IBinInteraction? bin
    )
        : base(fileIoHandler, entries)
    {
        _infoProvider = infoProvider;
        _pathTools = infoProvider.PathTools;
        _destinationDir = destinationDir;
        _move = move;
        _conflicts = conflicts;
        _bin = bin;
        _journal = entries.Select(_ => new List<Step>()).ToArray();
    }

    protected override IResult InvokeAction(IFileSystemEntry entry, int index)
    {
        if (index == 0)
            _cancelled = false;
        List<Step> log = _journal[index];
        log.Clear();
        if (_cancelled)
            return SimpleResult.Ok();

        IResult result = Transfer(entry.PathToEntry, entry is DirectoryEntry, entry.Name, _destinationDir, log);
        if (_cancelled)
            return SimpleResult.Error("Operation was cancelled.");
        return result;
    }

    protected override IResult UndoAction(IFileSystemEntry entry, int index)
    {
        Result result = Result.Ok();
        List<Step> log = _journal[index];
        for (int i = log.Count - 1; i >= 0; i--)
        {
            IResult r = Undo(log[i]);
            result.MergeResult(r);
            if (!r.IsOk)
                return result; // later steps depend on this one
        }
        log.Clear();
        return result;
    }

    private IResult Transfer(string source, bool isDir, string name, string destinationDir, List<Step> log)
    {
        string target = _pathTools.Combine(destinationDir, name);
        ExistsInfo existing = _infoProvider.Exists(target);
        if (!existing.AsPath)
            return Place(source, isDir, destinationDir, target, log);

        if (_conflicts is null)
            return SimpleResult.Error($"\"{name}\" already exists in \"{destinationDir}\". It was skipped.");

        if (isDir && existing.AsDir)
            return Merge(source, name, target, log);

        if (!isDir && existing.AsFile)
            return Replace(source, name, destinationDir, target, log);

        return SimpleResult.Error(
            $"\"{name}\" was skipped: \"{destinationDir}\" already has a {(existing.AsDir ? "folder" : "file")} with that name."
        );
    }

    private IResult Merge(string source, string name, string target, List<Step> log)
    {
        if (_pathTools.PathsAreEqual(source, target))
            return SimpleResult.Ok();

        switch (_conflicts!.ResolveFolder(new FolderConflict(name, source, target, _move)))
        {
            case FolderConflictChoice.Cancel:
                _cancelled = true;
                return SimpleResult.Ok();
            case FolderConflictChoice.Skip:
                return SimpleResult.Ok();
        }

        var contents = _infoProvider.GetPathEntries(source, includeHidden: true, includeOs: true);
        if (!contents.IsOk)
            return contents;

        Result result = Result.Ok();
        foreach (DirectoryEntryInfo dir in contents.Value.Dirs)
        {
            if (_cancelled || Token.IsCancellationRequested)
                return result;
            result.MergeResult(Transfer(dir.PathToEntry, true, dir.Name, target, log));
        }
        foreach (FileEntryInfo file in contents.Value.Files)
        {
            if (_cancelled || Token.IsCancellationRequested)
                return result;
            result.MergeResult(Transfer(file.PathToEntry, false, file.Name, target, log));
        }

        // A moved folder whose contents all went across is removed, as Explorer does; anything
        // skipped stays behind in it.
        if (_move && result.IsOk && IsEmpty(source) && FileIoHandler.DeleteDir(source).IsOk)
            log.Add(new RemovedEmptyDir(source));
        return result;
    }

    private bool IsEmpty(string dir) =>
        _infoProvider.GetPathEntries(dir, includeHidden: true, includeOs: true) is { IsOk: true } r
        && r.Value.Dirs.Count == 0
        && r.Value.Files.Count == 0;

    private IResult Replace(string source, string name, string destinationDir, string target, List<Step> log)
    {
        if (_pathTools.PathsAreEqual(source, target))
            return SimpleResult.Ok();

        FileConflictChoice choice = _conflicts!.ResolveFile(
            new FileConflict(name, ConflictSide.Of(source), ConflictSide.Of(target), _move)
        );
        if (choice == FileConflictChoice.Cancel)
        {
            _cancelled = true;
            return SimpleResult.Ok();
        }
        if (choice == FileConflictChoice.Skip)
            return SimpleResult.Ok();

        // The replaced file goes to the Recycle Bin so that undo can put it back.
        if (_bin?.MoveFileToTrash(target) is { IsOk: true })
            log.Add(new Trashed(target, false));
        else if (!_conflicts.ConfirmPermanentReplace(target))
            return SimpleResult.Ok();
        else if (FileIoHandler.DeleteFile(target) is { IsOk: false } deleteError)
            return deleteError;

        return Place(source, false, destinationDir, target, log);
    }

    private IResult Place(string source, bool isDir, string destinationDir, string target, List<Step> log)
    {
        while (true)
        {
            IResult result = PlaceOnce(source, isDir, destinationDir, target, log);
            // Explorer's "File In Use": a file another program holds open can be retried once
            // it's closed, skipped, or the whole operation cancelled.
            if (result.IsOk || isDir || _conflicts is null || Token.IsCancellationRequested
                || !(FileInUse.IsLocked(source) || FileInUse.IsLocked(target)))
                return result;
            switch (_conflicts.ResolveInUse(source, _move))
            {
                case InUseChoice.TryAgain:
                    continue;
                case InUseChoice.Cancel:
                    _cancelled = true;
                    return SimpleResult.Ok();
                default:
                    return SimpleResult.Ok();
            }
        }
    }

    private IResult PlaceOnce(string source, bool isDir, string destinationDir, string target, List<Step> log)
    {
        IResult result = (_move, FileIoHandler, isDir) switch
        {
            (true, IProgressFileIo io, true) => io.MoveDirTo(source, destinationDir, Reporter, Token),
            (true, IProgressFileIo io, false) => io.MoveFileTo(source, destinationDir, Reporter, Token),
            (true, _, true) => FileIoHandler.MoveDirTo(source, destinationDir),
            (true, _, false) => FileIoHandler.MoveFileTo(source, destinationDir),
            (false, IProgressFileIo io, true) => io.CopyDirTo(source, destinationDir, Reporter, Token),
            (false, IProgressFileIo io, false) => io.CopyFileTo(source, destinationDir, Reporter, Token),
            (false, _, true) => FileIoHandler.CopyDirTo(source, destinationDir),
            (false, _, false) => FileIoHandler.CopyFileTo(source, destinationDir),
        };
        if (result.IsOk)
            log.Add(_move ? new Moved(source, target, isDir) : new Created(target, isDir));
        return result;
    }

    private IResult Undo(Step step)
    {
        switch (step)
        {
            case Created c:
                return c.IsDir ? FileIoHandler.DeleteDir(c.Path) : FileIoHandler.DeleteFile(c.Path);

            case Moved m:
            {
                string backDir = _pathTools.GetParentDir(m.From);
                if (DestinationConflict.Check(_infoProvider, backDir, _pathTools.GetFileName(m.From)) is { } conflict)
                    return conflict;
                return (FileIoHandler, m.IsDir) switch
                {
                    (IProgressFileIo io, true) => io.MoveDirTo(m.To, backDir, Reporter, Token),
                    (IProgressFileIo io, false) => io.MoveFileTo(m.To, backDir, Reporter, Token),
                    (_, true) => FileIoHandler.MoveDirTo(m.To, backDir),
                    _ => FileIoHandler.MoveFileTo(m.To, backDir),
                };
            }

            case Trashed t:
                return _bin is null
                    ? SimpleResult.Error($"\"{t.Path}\" can't be restored.")
                    : t.IsDir ? _bin.RestoreDir(t.Path) : _bin.RestoreFile(t.Path);

            case RemovedEmptyDir r:
                return _infoProvider.Exists(r.Path).AsDir
                    ? SimpleResult.Ok()
                    : FileIoHandler.NewDirAt(_pathTools.GetParentDir(r.Path), _pathTools.GetFileName(r.Path));

            default:
                return SimpleResult.Ok();
        }
    }

    // Only moves across volumes transfer bytes; same-volume moves are renames.
    protected override long MeasureInvokeBytes(CancellationToken ct)
    {
        if (FileIoHandler is not IProgressFileIo io)
            return 0;
        IEnumerable<string> paths = Entries.Select(e => e.PathToEntry);
        if (_move)
            paths = paths.Where(p => !io.IsRenameMove(p, _destinationDir));
        return io.MeasureBytes(paths, ct);
    }
}
