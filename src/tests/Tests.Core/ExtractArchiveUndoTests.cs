using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations.Undoable;
using FileSurfer.Core.Services.Shell;

namespace Tests.Core;

public sealed class ExtractArchiveUndoTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("winnux-extract-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    // Records what went to the "bin" by moving it aside, so the test can see it was kept.
    private sealed class FakeBin(string binDir) : IBinInteraction
    {
        public List<string> Trashed { get; } = [];

        public IResult MoveFileToTrash(string filePath)
        {
            Trashed.Add(filePath);
            File.Move(filePath, Path.Combine(binDir, Path.GetFileName(filePath)));
            return Result.Ok();
        }

        public IResult MoveDirToTrash(string dirPath)
        {
            Trashed.Add(dirPath);
            Directory.Move(dirPath, Path.Combine(binDir, Path.GetFileName(dirPath)));
            return Result.Ok();
        }

        public IResult RestoreFile(string originalFilePath) => Result.Ok();
        public IResult RestoreDir(string originalDirPath) => Result.Ok();
        public void Dispose() { }
    }

    private string BinDir()
    {
        string bin = Path.Combine(_dir, "bin");
        Directory.CreateDirectory(bin);
        return bin;
    }

    [Fact]
    public async Task A_new_destination_folder_goes_to_the_bin_as_a_whole()
    {
        FakeBin bin = new(BinDir());
        string dest = Path.Combine(_dir, "photos");
        ExtractArchive op = new(bin, dest, (_, _) =>
        {
            Directory.CreateDirectory(Path.Combine(dest, "sub"));
            File.WriteAllText(Path.Combine(dest, "sub", "a.jpg"), "x");
            return Task.FromResult<IResult>(Result.Ok());
        });

        await op.InvokeAsync(ProgressReporter.None, CancellationToken.None);
        Assert.Equal([dest], op.Created);

        Assert.True((await op.UndoAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.False(Directory.Exists(dest));
        Assert.True(File.Exists(Path.Combine(_dir, "bin", "photos", "sub", "a.jpg"))); // recoverable
    }

    [Fact]
    public async Task In_an_existing_folder_only_the_new_items_go()
    {
        FakeBin bin = new(BinDir());
        string dest = Path.Combine(_dir, "existing");
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "mine.txt"), "keep");
        ExtractArchive op = new(bin, dest, (_, _) =>
        {
            File.WriteAllText(Path.Combine(dest, "from-archive.txt"), "x");
            return Task.FromResult<IResult>(Result.Ok());
        });

        await op.InvokeAsync(ProgressReporter.None, CancellationToken.None);
        await op.UndoAsync(ProgressReporter.None, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(dest, "mine.txt")));
        Assert.False(File.Exists(Path.Combine(dest, "from-archive.txt")));
        Assert.Equal([Path.Combine(dest, "from-archive.txt")], bin.Trashed);
    }
}
