using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileInformation;

namespace FileSurfer.Core.Services.FileOperations.Undoable;

/// <summary>
/// Saving properties edited in the Details pane (title, artists, tags…). The original file is
/// copied aside first: a failed save puts it back, and undo restores it exactly (unless the file
/// was changed by something else since).
/// </summary>
public sealed class EditMediaTags : IUndoableFileOperation
{
    private static readonly string BackupRoot = Path.Combine(Path.GetTempPath(), "winnux-undo", "tags");

    private readonly string _path;
    private readonly IReadOnlyDictionary<string, string> _changes;
    private string? _backup;
    private DateTime _savedWriteTime;
    private DateTime _originalWriteTime;

    public EditMediaTags(string path, IReadOnlyDictionary<string, string> changes)
    {
        _path = path;
        _changes = changes;
    }

    public Task<IResult> InvokeAsync(ProgressReporter reporter, CancellationToken ct) =>
        Task.Run<IResult>(() =>
        {
            try
            {
                if (_backup is null)
                {
                    RemoveOldBackups();
                    string dir = Path.Combine(BackupRoot, Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    _backup = Path.Combine(dir, Path.GetFileName(_path));
                    _originalWriteTime = File.GetLastWriteTimeUtc(_path);
                    File.Copy(_path, _backup);
                }

                SimpleResult written = MediaTagEditor.Write(_path, _changes);
                if (!written.IsOk)
                {
                    Restore(); // the write may have stopped half-way
                    return written;
                }
                _savedWriteTime = File.GetLastWriteTimeUtc(_path);
                return SimpleResult.Ok();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return SimpleResult.Error($"Couldn't save the properties of \"{Path.GetFileName(_path)}\": {ex.Message}");
            }
        });

    public Task<IResult> UndoAsync(ProgressReporter reporter, CancellationToken ct) =>
        Task.Run<IResult>(() =>
        {
            if (_backup is null || !File.Exists(_backup))
                return SimpleResult.Error("The original file is no longer available to undo with.");
            if (!File.Exists(_path) || File.GetLastWriteTimeUtc(_path) != _savedWriteTime)
                return SimpleResult.Error(
                    $"\"{Path.GetFileName(_path)}\" was changed after its properties were saved, so it wasn't put back."
                );
            try
            {
                Restore();
                return SimpleResult.Ok();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return SimpleResult.Error($"Couldn't undo: {ex.Message}");
            }
        });

    private void Restore()
    {
        if (_backup is null)
            return;
        File.Copy(_backup, _path, overwrite: true);
        File.SetLastWriteTimeUtc(_path, _originalWriteTime);
    }

    // Backups from earlier sessions (more than two days old) are no longer reachable by undo.
    private static void RemoveOldBackups()
    {
        try
        {
            if (!Directory.Exists(BackupRoot))
                return;
            foreach (string dir in Directory.GetDirectories(BackupRoot))
                if (Directory.GetCreationTimeUtc(dir) < DateTime.UtcNow.AddDays(-2))
                    Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort
        }
    }
}
