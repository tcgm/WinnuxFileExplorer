using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations.Undoable;

namespace Tests.Core;

public sealed class CreateItemsInTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("winnux-create-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public async Task Undo_removes_what_was_created_and_keeps_what_was_there()
    {
        File.WriteAllText(Path.Combine(_dir, "existing.txt"), "keep");
        CreateItemsIn op = new(_dir, () =>
        {
            File.WriteAllText(Path.Combine(_dir, "a - Shortcut.lnk"), "link");
            return Result.Ok();
        });

        Assert.True((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal([Path.Combine(_dir, "a - Shortcut.lnk")], op.Created);

        Assert.True((await op.UndoAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.False(File.Exists(Path.Combine(_dir, "a - Shortcut.lnk")));
        Assert.True(File.Exists(Path.Combine(_dir, "existing.txt")));

        // Redo creates it again.
        await op.InvokeAsync(ProgressReporter.None, CancellationToken.None);
        Assert.True(File.Exists(Path.Combine(_dir, "a - Shortcut.lnk")));
    }

    [Fact]
    public async Task A_created_folder_that_has_since_filled_up_is_left_alone()
    {
        string folder = Path.Combine(_dir, "made");
        CreateItemsIn op = new(_dir, () =>
        {
            Directory.CreateDirectory(folder);
            return Result.Ok();
        });
        await op.InvokeAsync(ProgressReporter.None, CancellationToken.None);
        File.WriteAllText(Path.Combine(folder, "work.txt"), "important");

        Assert.False((await op.UndoAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.True(File.Exists(Path.Combine(folder, "work.txt")));
    }

    [Fact]
    public async Task Undoing_a_link_to_a_folder_removes_only_the_link()
    {
        if (OperatingSystem.IsWindows())
            return; // symbolic links need extra rights there

        string target = Path.Combine(_dir, "target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "inside.txt"), "x");
        string links = Path.Combine(_dir, "links");
        Directory.CreateDirectory(links);
        CreateItemsIn op = new(links, () =>
        {
            Directory.CreateSymbolicLink(Path.Combine(links, "target"), target);
            return Result.Ok();
        });
        await op.InvokeAsync(ProgressReporter.None, CancellationToken.None);

        Assert.True((await op.UndoAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.False(Directory.Exists(Path.Combine(links, "target")));
        Assert.True(File.Exists(Path.Combine(target, "inside.txt")));
    }
}
