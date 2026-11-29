using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;

namespace FileSurfer.Core.Services.FileOperations.Undoable;

/// <summary>
/// Picture Tools' Rotate left / Rotate right on a set of images; undo turns them back.
/// </summary>
public sealed class RotateImages : IUndoableFileOperation
{
    private readonly IReadOnlyList<string> _paths;
    private readonly bool _clockwise;

    public RotateImages(IReadOnlyList<string> paths, bool clockwise)
    {
        _paths = paths;
        _clockwise = clockwise;
    }

    public Task<IResult> InvokeAsync(ProgressReporter reporter, CancellationToken ct) => Run(_clockwise, reporter, ct);

    public Task<IResult> UndoAsync(ProgressReporter reporter, CancellationToken ct) => Run(!_clockwise, reporter, ct);

    private Task<IResult> Run(bool clockwise, ProgressReporter reporter, CancellationToken ct) =>
        Task.Run<IResult>(() =>
        {
            Result result = Result.Ok();
            CountingReporter counter = new(reporter, _paths.Count);
            foreach (string path in _paths)
            {
                if (ct.IsCancellationRequested)
                    break;
                counter.ReportItem($"Rotating \"{System.IO.Path.GetFileName(path)}\"");
                result.MergeResult(ImageRotation.Rotate(path, clockwise));
            }
            return result;
        });
}
