using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;

namespace FileSurfer.Core.Services.FileOperations;

/// <summary>
/// Copy and move operations that report bytes, can be paused and can be cancelled in the middle
/// of a file. Implemented by the local file I/O handlers; copy and move operations use it when
/// their handler supports it and fall back to <see cref="IFileIoHandler"/> otherwise.
/// </summary>
public interface IProgressFileIo
{
    /// <summary>
    /// Sums the bytes that copying <paramref name="paths"/> will transfer.
    /// </summary>
    public long MeasureBytes(IEnumerable<string> paths, CancellationToken ct);

    /// <summary>
    /// Gets whether moving <paramref name="path"/> into <paramref name="destinationDir"/> is a
    /// rename (same volume) rather than a copy and delete.
    /// </summary>
    public bool IsRenameMove(string path, string destinationDir);

    public IResult CopyFileTo(string filePath, string destinationDir, ProgressReporter reporter, CancellationToken ct);

    public IResult CopyDirTo(string dirPath, string destinationDir, ProgressReporter reporter, CancellationToken ct);

    public IResult MoveFileTo(string filePath, string destinationDir, ProgressReporter reporter, CancellationToken ct);

    public IResult MoveDirTo(string dirPath, string destinationDir, ProgressReporter reporter, CancellationToken ct);

    public IResult DuplicateFile(string filePath, string copyName, ProgressReporter reporter, CancellationToken ct);

    public IResult DuplicateDir(string dirPath, string copyName, ProgressReporter reporter, CancellationToken ct);
}

/// <summary>
/// <see cref="IProgressFileIo"/> for local paths on top of a <see cref="LocalCopier"/>. Moves
/// within a volume are renames; moves across volumes copy, then delete the source only once the
/// copy fully succeeded.
/// </summary>
public sealed class LocalProgressFileIo : IProgressFileIo
{
    private readonly LocalCopier _copier;
    private readonly Func<string, string, bool> _sameVolume;

    public LocalProgressFileIo(LocalCopier copier, Func<string, string, bool>? sameVolume = null)
    {
        _copier = copier;
        _sameVolume = sameVolume ?? VolumeTools.SameVolume;
    }

    public long MeasureBytes(IEnumerable<string> paths, CancellationToken ct) => _copier.MeasureBytes(paths, ct);

    public bool IsRenameMove(string path, string destinationDir) => _sameVolume(path, destinationDir);

    public IResult CopyFileTo(string filePath, string destinationDir, ProgressReporter reporter, CancellationToken ct) =>
        Run(() => _copier.CopyFile(filePath, Target(filePath, destinationDir), reporter, ct));

    public IResult CopyDirTo(string dirPath, string destinationDir, ProgressReporter reporter, CancellationToken ct) =>
        Run(() => _copier.CopyDirectory(dirPath, Target(dirPath, destinationDir), reporter, ct));

    public IResult DuplicateFile(string filePath, string copyName, ProgressReporter reporter, CancellationToken ct) =>
        Path.GetDirectoryName(filePath) is not { } parent
            ? SimpleResult.Error("Can't duplicate a root directory.")
            : Run(() => _copier.CopyFile(filePath, Path.Combine(parent, copyName), reporter, ct));

    public IResult DuplicateDir(string dirPath, string copyName, ProgressReporter reporter, CancellationToken ct) =>
        Path.GetDirectoryName(dirPath) is not { } parent
            ? SimpleResult.Error("Can't duplicate a root directory.")
            : Run(() => _copier.CopyDirectory(dirPath, Path.Combine(parent, copyName), reporter, ct));

    public IResult MoveFileTo(string filePath, string destinationDir, ProgressReporter reporter, CancellationToken ct)
    {
        string target = Target(filePath, destinationDir);
        if (_sameVolume(filePath, destinationDir))
            return Run(() => File.Move(filePath, target));

        IResult copied = Run(() => _copier.CopyFile(filePath, target, reporter, ct));
        return copied.IsOk ? DeleteSource(filePath, () => File.Delete(filePath)) : copied;
    }

    public IResult MoveDirTo(string dirPath, string destinationDir, ProgressReporter reporter, CancellationToken ct)
    {
        string target = Target(dirPath, destinationDir);
        if (Directory.Exists(target) || File.Exists(target))
            return SimpleResult.Error($"\"{target}\" already exists.");
        if (_sameVolume(dirPath, destinationDir))
            return Run(() => Directory.Move(dirPath, target));

        IResult copied = Run(() => _copier.CopyDirectory(dirPath, target, reporter, ct));
        return copied.IsOk ? DeleteSource(dirPath, () => Directory.Delete(dirPath, true)) : copied;
    }

    private static string Target(string path, string destinationDir) =>
        Path.Combine(destinationDir, Path.GetFileName(Path.TrimEndingDirectorySeparator(path)));

    private static IResult DeleteSource(string path, Action delete)
    {
        try
        {
            delete();
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(
                $"\"{Path.GetFileName(path)}\" was copied, but the original could not be removed: {ex.Message}"
            );
        }
    }

    private static IResult Run(Action action)
    {
        try
        {
            action();
            return SimpleResult.Ok();
        }
        catch (OperationCanceledException)
        {
            return SimpleResult.Error("Operation was cancelled.");
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }
}
