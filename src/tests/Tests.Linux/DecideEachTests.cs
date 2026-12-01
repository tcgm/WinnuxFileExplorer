using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.Services.FileOperations.Undoable;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Linux.Models.FileInformation;
using FileSurfer.Linux.Services.FileOperations;
using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

/// <summary>
/// "Let me decide for each file" on real files: every clash is listed once, each answer is
/// applied (replace, skip, keep both), and undo restores the folders.
/// </summary>
public sealed class DecideEachTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-decide-").FullName;
    private readonly LinuxFileInfoProvider _info = new(new LinuxShellHandler());
    private readonly LinuxFileIoHandler _io = new();

    public void Dispose() => Directory.Delete(_root, true);

    private string P(params string[] parts) => Path.Combine([_root, .. parts]);

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private sealed class FolderBin(string dir) : IBinInteraction
    {
        public IResult MoveFileToTrash(string filePath)
        {
            Directory.CreateDirectory(dir);
            File.Move(filePath, Path.Combine(dir, filePath.Replace('/', '_')));
            return SimpleResult.Ok();
        }

        public IResult MoveDirToTrash(string dirPath) => SimpleResult.Error("not used");

        public IResult RestoreFile(string originalFilePath)
        {
            File.Move(Path.Combine(dir, originalFilePath.Replace('/', '_')), originalFilePath);
            return SimpleResult.Ok();
        }

        public IResult RestoreDir(string originalDirPath) => SimpleResult.Error("not used");

        public void Dispose() { }
    }

    // Picks "Let me decide" at the first clash, then answers the list by file name.
    private sealed class Decider(Dictionary<string, KeepChoice> byName) : IConflictResolver
    {
        public List<string> Listed { get; } = [];
        public int FileQuestions { get; private set; }

        public FileConflictChoice ResolveFile(FileConflict conflict)
        {
            FileQuestions++;
            return FileConflictChoice.DecideEach;
        }

        public FolderConflictChoice ResolveFolder(FolderConflict conflict) => throw new InvalidOperationException("asked about a folder");
        public bool ConfirmPermanentReplace(string path) => false;

        public IReadOnlyDictionary<string, KeepChoice>? DecideEach(IReadOnlyList<FileConflict> conflicts)
        {
            Listed.AddRange(conflicts.Select(c => c.Name));
            return conflicts.ToDictionary(c => c.Destination.Path, c => byName[c.Name]);
        }
    }

    private IFileSystemEntry F(string path) => new FileEntry(path, LocalPathTools.Instance);
    private IFileSystemEntry D(string path) => new DirectoryEntry(path, LocalPathTools.Instance);

    [Fact]
    public async Task Each_answer_is_applied_and_undo_restores_everything()
    {
        if (OperatingSystem.IsWindows())
            return;
        Write(P("src", "a.txt"), "new a");
        Write(P("src", "b.txt"), "new b");
        Write(P("src", "c.txt"), "new c");
        Write(P("src", "sub", "d.txt"), "new d");
        Write(P("dest", "a.txt"), "old a");
        Write(P("dest", "b.txt"), "old b");
        Write(P("dest", "c.txt"), "old c");
        Write(P("dest", "sub", "d.txt"), "old d");

        Decider decider = new(new()
        {
            ["a.txt"] = KeepChoice.Source,
            ["b.txt"] = KeepChoice.Destination,
            ["c.txt"] = KeepChoice.Both,
            ["d.txt"] = KeepChoice.Both,
        });
        CopyFilesTo op = new(_info, _io,
            [F(P("src", "a.txt")), F(P("src", "b.txt")), F(P("src", "c.txt")), D(P("src", "sub"))],
            P("dest"), decider, new FolderBin(P("bin")));

        IResult result = await op.InvokeAsync(ProgressReporter.None, CancellationToken.None);

        Assert.True(result.IsOk, string.Join("; ", result.Errors));
        Assert.Equal(1, decider.FileQuestions); // asked once, then the list
        Assert.Equal(["a.txt", "b.txt", "c.txt", "d.txt"], decider.Listed.Order());
        Assert.Equal("new a", File.ReadAllText(P("dest", "a.txt")));
        Assert.Equal("old b", File.ReadAllText(P("dest", "b.txt")));
        Assert.Equal("old c", File.ReadAllText(P("dest", "c.txt")));
        Assert.Equal("new c", File.ReadAllText(P("dest", "c (2).txt")));
        Assert.Equal("new d", File.ReadAllText(P("dest", "sub", "d (2).txt")));
        Assert.DoesNotContain(Directory.GetDirectories(P("dest")), d => Path.GetFileName(d).StartsWith(".winnux", StringComparison.Ordinal));

        Assert.True((await op.UndoAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal("old a", File.ReadAllText(P("dest", "a.txt")));
        Assert.False(File.Exists(P("dest", "c (2).txt")));
        Assert.False(File.Exists(P("dest", "sub", "d (2).txt")));
    }

    [Fact]
    public async Task Keeping_both_on_a_move_renames_and_undo_moves_it_back_under_its_name()
    {
        if (OperatingSystem.IsWindows())
            return;
        Write(P("src", "c.txt"), "new c");
        Write(P("dest", "c.txt"), "old c");
        Decider decider = new(new() { ["c.txt"] = KeepChoice.Both });
        MoveFilesTo op = new(_info, _io, [F(P("src", "c.txt"))], P("dest"), decider, new FolderBin(P("bin")));

        Assert.True((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.False(File.Exists(P("src", "c.txt")));
        Assert.Equal("new c", File.ReadAllText(P("dest", "c (2).txt")));

        Assert.True((await op.UndoAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal("new c", File.ReadAllText(P("src", "c.txt")));
        Assert.Equal("old c", File.ReadAllText(P("dest", "c.txt")));
        Assert.False(File.Exists(P("dest", "c (2).txt")));
    }
}
