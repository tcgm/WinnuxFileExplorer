using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Core.Services.FileOperations.Undoable;

/// <summary>
/// Extract all, undoably. Undo sends what the extraction made to the Recycle Bin (never deletes
/// it, since the files may have been edited since): the destination folder when the extraction
/// created it, otherwise just the top-level items that appeared in it. Redo extracts again.
/// </summary>
public sealed class ExtractArchive(
    IBinInteraction bin,
    string destination,
    Func<ProgressReporter, CancellationToken, Task<IResult>> extract
) : IUndoableFileOperation
{
    private List<string> _created = [];

    /// <summary>
    /// Gets what the last extraction created (the destination itself, or entries in it).
    /// </summary>
    public IReadOnlyList<string> Created => _created;

    public async Task<IResult> InvokeAsync(ProgressReporter reporter, CancellationToken ct)
    {
        bool existed = Directory.Exists(destination);
        HashSet<string> before = existed ? Entries() : [];
        try
        {
            return await extract(reporter, ct);
        }
        finally
        {
            _created = !existed
                ? (Directory.Exists(destination) ? [destination] : [])
                : Entries().Where(p => !before.Contains(p)).ToList();
        }
    }

    public Task<IResult> UndoAsync(ProgressReporter reporter, CancellationToken ct) =>
        Task.Run<IResult>(() =>
        {
            Result result = Result.Ok();
            foreach (string path in _created)
            {
                ct.ThrowIfCancellationRequested();
                if (Directory.Exists(path))
                    result.MergeResult(bin.MoveDirToTrash(path));
                else if (File.Exists(path))
                    result.MergeResult(bin.MoveFileToTrash(path));
            }
            return result;
        }, ct);

    private HashSet<string> Entries()
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(destination).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
