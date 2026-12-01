using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;

namespace FileSurfer.Core.Services.FileOperations.Undoable;

/// <summary>
/// Makes "create something in a local folder" undoable when the creator doesn't report what it
/// made (shortcuts, a pasted image): the entries that appear in <c>folder</c> during the
/// operation are what undo removes. Undo never deletes recursively: a link is removed (not its
/// target), and a real folder only if it is still empty.
/// </summary>
public sealed class CreateItemsIn(string folder, Func<IResult> create) : IUndoableFileOperation
{
    private List<string> _created = [];

    /// <summary>
    /// Gets the entries the last run created.
    /// </summary>
    public IReadOnlyList<string> Created => _created;

    public Task<IResult> InvokeAsync(ProgressReporter reporter, CancellationToken ct) =>
        Task.Run(() =>
        {
            HashSet<string> before = Snapshot();
            IResult result = create();
            _created = Snapshot().Where(p => !before.Contains(p)).ToList();
            return result;
        }, ct);

    public Task<IResult> UndoAsync(ProgressReporter reporter, CancellationToken ct) =>
        Task.Run<IResult>(() =>
        {
            Result result = Result.Ok();
            foreach (string path in _created)
            {
                try
                {
                    FileSystemInfo info = Directory.Exists(path) && new DirectoryInfo(path).LinkTarget is null
                        ? new DirectoryInfo(path)
                        : new FileInfo(path);
                    if (!info.Exists && info.LinkTarget is null)
                        continue; // already gone
                    if (info is DirectoryInfo dir && dir.EnumerateFileSystemInfos().Any())
                    {
                        result.AddError($"\"{dir.Name}\" isn't empty any more, so it was left in place.");
                        continue;
                    }
                    info.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result.AddError(ex.Message);
                }
            }
            return result;
        }, ct);

    private HashSet<string> Snapshot()
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(folder).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
