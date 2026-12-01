using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.Services.FileOperations.Undoable;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Linux.Models.FileInformation;
using FileSurfer.Linux.Services.FileOperations;
using FileSurfer.Linux.Services.Shell;
using Mocks;

namespace Tests.Linux;

/// <summary>
/// Copies and moves between file systems (local and a remote one without a Recycle Bin, as
/// SFTP) on real files: clashes are resolved like same-file-system transfers and undo puts
/// everything back.
/// </summary>
public sealed class CrossFileSystemTransferTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-xfs-").FullName;
    private readonly MockFileSystem _local;
    private readonly MockFileSystem _remote;

    public CrossFileSystemTransferTests()
    {
        LinuxFileInfoProvider info = new(new LinuxShellHandler());
        _local = new MockFileSystem { Local = true, FileInfoProvider = info, FileIoHandler = new LinuxFileIoHandler(), BinInteraction = new FolderBin(P("bin")) };
        _remote = new MockFileSystem { Local = false, FileInfoProvider = info, FileIoHandler = new LinuxFileIoHandler(), BinInteraction = new FolderBin(P("nobin")) };
        Directory.CreateDirectory(P("local"));
        Directory.CreateDirectory(P("remote"));
    }

    public void Dispose() => Directory.Delete(_root, true);

    private string P(params string[] parts) => Path.Combine([_root, .. parts]);

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static FileEntry FileAt(string path) => new(path, LocalPathTools.Instance);

    private static DirectoryEntry DirAt(string path) => new(path, LocalPathTools.Instance);

    private sealed class FolderBin(string dir) : IBinInteraction
    {
        private string Slot(string path) => Path.Combine(dir, path.Replace('/', '_'));

        public IResult MoveFileToTrash(string filePath)
        {
            Directory.CreateDirectory(dir);
            File.Move(filePath, Slot(filePath));
            return SimpleResult.Ok();
        }

        public IResult MoveDirToTrash(string dirPath)
        {
            Directory.CreateDirectory(dir);
            Directory.Move(dirPath, Slot(dirPath));
            return SimpleResult.Ok();
        }

        public IResult RestoreFile(string originalFilePath)
        {
            File.Move(Slot(originalFilePath), originalFilePath);
            return SimpleResult.Ok();
        }

        public IResult RestoreDir(string originalDirPath)
        {
            Directory.Move(Slot(originalDirPath), originalDirPath);
            return SimpleResult.Ok();
        }

        public void Dispose() { }
    }

    private sealed class Answers(FileConflictChoice file, bool permanent = true) : IConflictResolver
    {
        public int PermanentQuestions { get; private set; }
        public Func<IReadOnlyList<FileConflict>, IReadOnlyDictionary<string, KeepChoice>?>? Decide { get; init; }

        public FileConflictChoice ResolveFile(FileConflict conflict) => file;

        public FolderConflictChoice ResolveFolder(FolderConflict conflict) => FolderConflictChoice.Merge;

        public bool ConfirmPermanentReplace(string path)
        {
            PermanentQuestions++;
            return permanent;
        }

        public IReadOnlyDictionary<string, KeepChoice>? DecideEach(IReadOnlyList<FileConflict> conflicts) => Decide?.Invoke(conflicts);
    }

    private static Task<IResult> Run(IUndoableFileOperation op) => op.InvokeAsync(ProgressReporter.None, CancellationToken.None);

    private static Task<IResult> Undo(IUndoableFileOperation op) => op.UndoAsync(ProgressReporter.None, CancellationToken.None);

    [Fact]
    public async Task Replacing_on_the_remote_side_asks_first_and_undo_removes_the_copy()
    {
        Write(P("local", "a.txt"), "new");
        Write(P("remote", "a.txt"), "old");
        Answers answers = new(FileConflictChoice.Replace);
        TransferAcrossFileSystems op = new(_local, _remote, [FileAt(P("local", "a.txt"))], P("remote"), move: false, answers);

        Assert.True((await Run(op)).IsOk);
        Assert.Equal(1, answers.PermanentQuestions); // no Recycle Bin there
        Assert.Equal("new", File.ReadAllText(P("remote", "a.txt")));

        Assert.True((await Undo(op)).IsOk);
        Assert.False(File.Exists(P("remote", "a.txt")));
        Assert.Equal("new", File.ReadAllText(P("local", "a.txt")));
    }

    [Fact]
    public async Task Declining_a_permanent_replace_leaves_the_remote_file()
    {
        Write(P("local", "a.txt"), "new");
        Write(P("remote", "a.txt"), "old");
        TransferAcrossFileSystems op = new(_local, _remote, [FileAt(P("local", "a.txt"))], P("remote"), move: false, new Answers(FileConflictChoice.Replace, permanent: false));

        Assert.True((await Run(op)).IsOk);
        Assert.Equal("old", File.ReadAllText(P("remote", "a.txt")));
    }

    [Fact]
    public async Task Replacing_locally_uses_the_bin_and_undo_restores_the_old_file()
    {
        Write(P("remote", "a.txt"), "new");
        Write(P("local", "a.txt"), "old");
        TransferAcrossFileSystems op = new(_remote, _local, [FileAt(P("remote", "a.txt"))], P("local"), move: false, new Answers(FileConflictChoice.Replace));

        Assert.True((await Run(op)).IsOk);
        Assert.Equal("new", File.ReadAllText(P("local", "a.txt")));

        Assert.True((await Undo(op)).IsOk);
        Assert.Equal("old", File.ReadAllText(P("local", "a.txt")));
    }

    [Fact]
    public async Task Moving_up_bins_the_local_original_and_undo_brings_it_back()
    {
        Write(P("local", "docs", "a.txt"), "a");
        TransferAcrossFileSystems op = new(_local, _remote, [DirAt(P("local", "docs"))], P("remote"), move: true, null);

        Assert.True((await Run(op)).IsOk);
        Assert.Equal("a", File.ReadAllText(P("remote", "docs", "a.txt")));
        Assert.False(Directory.Exists(P("local", "docs")));

        Assert.True((await Undo(op)).IsOk);
        Assert.Equal("a", File.ReadAllText(P("local", "docs", "a.txt")));
        Assert.False(Directory.Exists(P("remote", "docs")));
    }

    [Fact]
    public async Task Moving_down_deletes_the_remote_original_and_undo_writes_it_back()
    {
        Write(P("remote", "a.txt"), "a");
        TransferAcrossFileSystems op = new(_remote, _local, [FileAt(P("remote", "a.txt"))], P("local"), move: true, null);

        Assert.True((await Run(op)).IsOk);
        Assert.False(File.Exists(P("remote", "a.txt")));

        Assert.True((await Undo(op)).IsOk);
        Assert.Equal("a", File.ReadAllText(P("remote", "a.txt")));
        Assert.False(File.Exists(P("local", "a.txt")));
    }

    [Fact]
    public async Task Folders_merge_and_keep_both_numbers_the_copy()
    {
        Write(P("local", "docs", "a.txt"), "new a");
        Write(P("local", "docs", "b.txt"), "b");
        Write(P("remote", "docs", "a.txt"), "old a");
        Answers answers = new(FileConflictChoice.DecideEach)
        {
            Decide = conflicts => conflicts.ToDictionary(c => c.Destination.Path, _ => KeepChoice.Both),
        };
        TransferAcrossFileSystems op = new(_local, _remote, [DirAt(P("local", "docs"))], P("remote"), move: false, answers);

        Assert.True((await Run(op)).IsOk);
        Assert.Equal("old a", File.ReadAllText(P("remote", "docs", "a.txt")));
        Assert.Equal("new a", File.ReadAllText(P("remote", "docs", "a (2).txt")));
        Assert.Equal("b", File.ReadAllText(P("remote", "docs", "b.txt")));

        Assert.True((await Undo(op)).IsOk);
        Assert.Equal(["a.txt"], Directory.GetFiles(P("remote", "docs")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Without_a_resolver_a_clash_is_an_error_and_nothing_is_overwritten()
    {
        Write(P("local", "a.txt"), "new");
        Write(P("remote", "a.txt"), "old");
        TransferAcrossFileSystems op = new(_local, _remote, [FileAt(P("local", "a.txt"))], P("remote"), move: true, null);

        Assert.False((await Run(op)).IsOk);
        Assert.Equal("old", File.ReadAllText(P("remote", "a.txt")));
        Assert.True(File.Exists(P("local", "a.txt")));
    }
}
