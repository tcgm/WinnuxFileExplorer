using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations.Undoable;
using Mocks.Services;

namespace Tests.Core;

/// <summary>
/// Copy and move must never merge into or overwrite an existing destination entry, so that undo
/// only ever removes what the operation itself created.
/// </summary>
public class CopyMoveConflictTests
{
    private static readonly string Root =
        Path.GetPathRoot(Path.GetFullPath($"{LocalPathTools.DirSeparator}"))
        ?? $"{LocalPathTools.DirSeparator}";

    private static string Abs(params string[] parts)
    {
        string path = Root;
        foreach (string part in parts)
            path = LocalPathTools.Combine(path, part);

        return path;
    }

    private static readonly string SrcDir = Abs("src");
    private static readonly string DestDir = Abs("dest");

    private static IFileSystemEntry[] Entries() =>
        [
            new FileEntry(LocalPathTools.Combine(SrcDir, "a.txt"), LocalPathTools.Instance),
            new DirectoryEntry(LocalPathTools.Combine(SrcDir, "docs"), LocalPathTools.Instance),
        ];

    private static bool Touched(MockFileIoHandler io, string name) =>
        io.Calls.Any(c => c.Args.OfType<string>().Any(a => a.EndsWith(name, StringComparison.Ordinal)));

    [Fact]
    public async Task Copy_SkipsEntryThatExistsAtDestination()
    {
        MockFileIoHandler io = new();
        FlattenInfoProviderMock info = new();
        info.SetExists(LocalPathTools.Combine(DestDir, "docs"), true);
        CopyFilesTo op = new(info, io, Entries(), DestDir);

        IResult result = await op.InvokeAsync(ProgressReporter.None, CancellationToken.None);

        Assert.False(result.IsOk);
        Assert.Contains(io.Calls, c => c.Method == nameof(MockFileIoHandler.CopyFileTo));
        Assert.DoesNotContain(io.Calls, c => c.Method == nameof(MockFileIoHandler.CopyDirTo));
    }

    [Fact]
    public async Task Copy_Undo_DeletesOnlyCreatedEntries()
    {
        MockFileIoHandler io = new();
        FlattenInfoProviderMock info = new();
        CopyFilesTo op = new(info, io, Entries(), DestDir);

        Assert.True((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.True((await op.UndoAsync(ProgressReporter.None, CancellationToken.None)).IsOk);

        Assert.Contains(
            io.Calls,
            c => c.Method == nameof(MockFileIoHandler.DeleteDir)
                && (string)c.Args[0] == LocalPathTools.Combine(DestDir, "docs")
        );
    }

    [Fact]
    public async Task Move_SkipsEntryThatExistsAtDestination()
    {
        MockFileIoHandler io = new();
        FlattenInfoProviderMock info = new();
        info.SetExists(LocalPathTools.Combine(DestDir, "a.txt"), true);
        MoveFilesTo op = new(info, io, Entries(), DestDir);

        IResult result = await op.InvokeAsync(ProgressReporter.None, CancellationToken.None);

        Assert.False(result.IsOk);
        Assert.DoesNotContain(io.Calls, c => c.Method == nameof(MockFileIoHandler.MoveFileTo));
        Assert.Contains(io.Calls, c => c.Method == nameof(MockFileIoHandler.MoveDirTo));
    }

    [Fact]
    public async Task Move_Undo_RefusesToOverwriteNewEntryAtOriginalLocation()
    {
        MockFileIoHandler io = new();
        FlattenInfoProviderMock info = new();
        MoveFilesTo op = new(info, io, Entries(), DestDir);
        Assert.True((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);

        // A new "a.txt" appeared in the source folder after the move.
        info.SetExists(LocalPathTools.Combine(SrcDir, "a.txt"), true);
        int callsBefore = io.Calls.Count;
        IResult undo = await op.UndoAsync(ProgressReporter.None, CancellationToken.None);

        Assert.False(undo.IsOk);
        Assert.DoesNotContain(
            io.Calls.Skip(callsBefore),
            c => c.Method == nameof(MockFileIoHandler.MoveFileTo)
        );
        Assert.Contains(
            io.Calls.Skip(callsBefore),
            c => c.Method == nameof(MockFileIoHandler.MoveDirTo)
        );
    }
}
