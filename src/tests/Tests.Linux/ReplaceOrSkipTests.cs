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
/// Replace / Skip / merge on real files: the replaced file goes to a (test) Recycle Bin, and undo
/// puts everything back the way it was.
/// </summary>
public sealed class ReplaceOrSkipTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-conflicts-").FullName;
    private readonly LinuxFileInfoProvider _info = new(new LinuxShellHandler());
    private readonly LinuxFileIoHandler _io = new();

    public void Dispose() => Directory.Delete(_root, true);

    private string P(params string[] parts) => Path.Combine([_root, .. parts]);

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    // A recycle bin in a folder: trashing moves the item there, restoring moves it back.
    private sealed class FolderBin(string dir) : IBinInteraction
    {
        public IResult MoveFileToTrash(string filePath)
        {
            Directory.CreateDirectory(dir);
            File.Move(filePath, Path.Combine(dir, Escape(filePath)));
            return SimpleResult.Ok();
        }

        public IResult MoveDirToTrash(string dirPath) => SimpleResult.Error("not used");

        public IResult RestoreFile(string originalFilePath)
        {
            File.Move(Path.Combine(dir, Escape(originalFilePath)), originalFilePath);
            return SimpleResult.Ok();
        }

        public IResult RestoreDir(string originalDirPath) => SimpleResult.Error("not used");

        private static string Escape(string path) => path.Replace('/', '_');

        public void Dispose() { }
    }

    // Answers from a script and records what was asked.
    private sealed class Answers(params object[] script) : IConflictResolver
    {
        private readonly Queue<object> _script = new(script);
        public List<string> Asked { get; } = [];

        public FileConflictChoice ResolveFile(FileConflict conflict)
        {
            Asked.Add("file " + conflict.Name);
            return (FileConflictChoice)_script.Dequeue();
        }

        public FolderConflictChoice ResolveFolder(FolderConflict conflict)
        {
            Asked.Add("folder " + conflict.Name);
            return (FolderConflictChoice)_script.Dequeue();
        }

        public bool ConfirmPermanentReplace(string path)
        {
            Asked.Add("permanent " + Path.GetFileName(path));
            return (bool)_script.Dequeue();
        }
    }

    private IFileSystemEntry File_(string path) => new FileEntry(path, LocalPathTools.Instance);

    private IFileSystemEntry Dir_(string path) => new DirectoryEntry(path, LocalPathTools.Instance);

    [Fact]
    public async Task Replace_sends_the_old_file_to_the_bin_and_undo_brings_it_back()
    {
        Write(P("src", "a.txt"), "new");
        Write(P("dest", "a.txt"), "old");
        Answers answers = new(FileConflictChoice.Replace);
        CopyFilesTo op = new(_info, _io, [File_(P("src", "a.txt"))], P("dest"), answers, new FolderBin(P("bin")));

        Assert.True((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal("new", File.ReadAllText(P("dest", "a.txt")));
        Assert.Equal(["file a.txt"], answers.Asked);

        Assert.True((await op.UndoAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal("old", File.ReadAllText(P("dest", "a.txt")));
        Assert.Equal("new", File.ReadAllText(P("src", "a.txt")));
    }

    [Fact]
    public async Task Skip_leaves_both_files_and_the_rest_still_copies()
    {
        Write(P("src", "a.txt"), "new");
        Write(P("src", "b.txt"), "b");
        Write(P("dest", "a.txt"), "old");
        CopyFilesTo op = new(_info, _io, [File_(P("src", "a.txt")), File_(P("src", "b.txt"))], P("dest"),
            new Answers(FileConflictChoice.Skip), new FolderBin(P("bin")));

        Assert.True((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal("old", File.ReadAllText(P("dest", "a.txt")));
        Assert.Equal("b", File.ReadAllText(P("dest", "b.txt")));

        Assert.True((await op.UndoAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal("old", File.ReadAllText(P("dest", "a.txt")));
        Assert.False(File.Exists(P("dest", "b.txt")));
    }

    [Fact]
    public async Task Moving_a_folder_onto_one_merges_it_and_undo_splits_it_again()
    {
        Write(P("src", "docs", "only-src.txt"), "s");
        Write(P("src", "docs", "both.txt"), "new");
        Write(P("src", "docs", "sub", "deep.txt"), "d");
        Write(P("dest", "docs", "only-dest.txt"), "d");
        Write(P("dest", "docs", "both.txt"), "old");
        Answers answers = new(FolderConflictChoice.Merge, FileConflictChoice.Replace);
        MoveFilesTo op = new(_info, _io, [Dir_(P("src", "docs"))], P("dest"), answers, new FolderBin(P("bin")));

        Assert.True((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal(["folder docs", "file both.txt"], answers.Asked);
        Assert.Equal("new", File.ReadAllText(P("dest", "docs", "both.txt")));
        Assert.True(File.Exists(P("dest", "docs", "only-src.txt")));
        Assert.True(File.Exists(P("dest", "docs", "only-dest.txt")));
        Assert.True(File.Exists(P("dest", "docs", "sub", "deep.txt")));
        Assert.False(Directory.Exists(P("src", "docs"))); // emptied by the move, so removed

        Assert.True((await op.UndoAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal("new", File.ReadAllText(P("src", "docs", "both.txt")));
        Assert.True(File.Exists(P("src", "docs", "only-src.txt")));
        Assert.True(File.Exists(P("src", "docs", "sub", "deep.txt")));
        Assert.Equal("old", File.ReadAllText(P("dest", "docs", "both.txt")));
        Assert.True(File.Exists(P("dest", "docs", "only-dest.txt")));
        Assert.False(File.Exists(P("dest", "docs", "only-src.txt")));
        Assert.False(Directory.Exists(P("dest", "docs", "sub")));
    }

    [Fact]
    public async Task Skipping_inside_a_merge_keeps_the_source_folder()
    {
        Write(P("src", "docs", "both.txt"), "new");
        Write(P("dest", "docs", "both.txt"), "old");
        MoveFilesTo op = new(_info, _io, [Dir_(P("src", "docs"))], P("dest"),
            new Answers(FolderConflictChoice.Merge, FileConflictChoice.Skip), new FolderBin(P("bin")));

        Assert.True((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal("new", File.ReadAllText(P("src", "docs", "both.txt")));
        Assert.Equal("old", File.ReadAllText(P("dest", "docs", "both.txt")));
    }

    [Fact]
    public async Task Cancel_stops_the_rest()
    {
        Write(P("src", "a.txt"), "new");
        Write(P("src", "b.txt"), "b");
        Write(P("dest", "a.txt"), "old");
        CopyFilesTo op = new(_info, _io, [File_(P("src", "a.txt")), File_(P("src", "b.txt"))], P("dest"),
            new Answers(FileConflictChoice.Cancel), new FolderBin(P("bin")));

        Assert.False((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal("old", File.ReadAllText(P("dest", "a.txt")));
        Assert.False(File.Exists(P("dest", "b.txt")));
    }

    [Fact]
    public async Task Without_a_bin_replacing_asks_for_a_permanent_overwrite()
    {
        Write(P("src", "a.txt"), "new");
        Write(P("dest", "a.txt"), "old");
        Answers no = new(FileConflictChoice.Replace, false);
        CopyFilesTo op = new(_info, _io, [File_(P("src", "a.txt"))], P("dest"), no, bin: null);
        Assert.True((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal("old", File.ReadAllText(P("dest", "a.txt")));

        Answers yes = new(FileConflictChoice.Replace, true);
        op = new(_info, _io, [File_(P("src", "a.txt"))], P("dest"), yes, bin: null);
        Assert.True((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal("new", File.ReadAllText(P("dest", "a.txt")));
        Assert.Equal(["file a.txt", "permanent a.txt"], yes.Asked);
    }

    [Fact]
    public async Task A_file_never_replaces_a_folder()
    {
        Write(P("src", "x"), "file");
        Directory.CreateDirectory(P("dest", "x"));
        Answers answers = new();
        CopyFilesTo op = new(_info, _io, [File_(P("src", "x"))], P("dest"), answers, new FolderBin(P("bin")));

        Assert.False((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Empty(answers.Asked);
        Assert.True(Directory.Exists(P("dest", "x")));
    }
}
