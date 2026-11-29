using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;

namespace FileSurfer.Core.Services.FileOperations.Undoable;

/// <summary>
/// Creates a file from a New-menu template; undo deletes it again (if it is still there).
/// </summary>
public sealed class CreateFromTemplate : IUndoableFileOperation
{
    private readonly FileTemplate _template;
    private readonly string _path;

    public CreateFromTemplate(FileTemplate template, string path)
    {
        _template = template;
        _path = path;
    }

    public Task<IResult> InvokeAsync(ProgressReporter reporter, CancellationToken ct) =>
        Task.Run<IResult>(() =>
        {
            try
            {
                _template.CreateAt(_path);
                return SimpleResult.Ok();
            }
            catch (Exception ex)
            {
                return SimpleResult.Error(ex.Message);
            }
        });

    public Task<IResult> UndoAsync(ProgressReporter reporter, CancellationToken ct) =>
        Task.Run<IResult>(() =>
        {
            try
            {
                if (File.Exists(_path))
                    File.Delete(_path);
                return SimpleResult.Ok();
            }
            catch (Exception ex)
            {
                return SimpleResult.Error(ex.Message);
            }
        });
}
