using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Core.Services.FileOperations.Undoable;

/// <summary>
/// Restores Recycle Bin items, undoably as in Explorer: undo sends them back to the Recycle Bin
/// from where they were restored, redo restores them again.
/// </summary>
public sealed class RestoreFromBin(IBinInteraction bin, TrashedItem[] items) : IUndoableFileOperation
{
    private bool _restoredOnce;

    public Task<IResult> InvokeAsync(ProgressReporter reporter, CancellationToken ct) =>
        Task.Run<IResult>(() =>
        {
            Result result = Result.Ok();
            foreach (TrashedItem item in items)
            {
                ct.ThrowIfCancellationRequested();
                // The first time, the exact items chosen; after an undo they're the newest bin
                // entries for their original paths.
                result.MergeResult(
                    !_restoredOnce ? bin.RestoreItem(item)
                    : item.IsDirectory ? bin.RestoreDir(item.OriginalPath)
                    : bin.RestoreFile(item.OriginalPath)
                );
            }
            _restoredOnce = true;
            return result;
        }, ct);

    public Task<IResult> UndoAsync(ProgressReporter reporter, CancellationToken ct) =>
        Task.Run<IResult>(() =>
        {
            Result result = Result.Ok();
            foreach (TrashedItem item in items.Reverse())
                result.MergeResult(item.IsDirectory ? bin.MoveDirToTrash(item.OriginalPath) : bin.MoveFileToTrash(item.OriginalPath));
            return result;
        }, ct);
}
