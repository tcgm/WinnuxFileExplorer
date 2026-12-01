using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Extensions;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;

namespace FileSurfer.Core.Services.FileOperations.Undoable;

/// <summary>
/// Writes a new file with the given content (a pasted image or text): undo deletes it, redo
/// writes it again.
/// </summary>
public sealed class WriteNewFile(IFileIoHandler fileIoHandler, IPathTools pathTools, string directory, string name, byte[] content)
    : IUndoableFileOperation
{
    public async Task<IResult> InvokeAsync(ProgressReporter reporter, CancellationToken ct)
    {
        using FileTransferStream stream = new(name, new MemoryStream(content));
        return await fileIoHandler.WriteFileStreamAsync(stream, directory, reporter, ct);
    }

    public Task<IResult> UndoAsync(ProgressReporter reporter, CancellationToken ct) =>
        fileIoHandler.DeleteFile(pathTools.Combine(directory, name)).ToTask();
}
