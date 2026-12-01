using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.Services.FileOperations.Undoable;
using FileSurfer.Windows.Models.FileInformation;
using FileSurfer.Windows.Services.FileOperations;

namespace Tests.Windows;

/// <summary>
/// Explorer's "File In Use": a move of a file another program holds open asks Try again / Skip /
/// Cancel instead of just failing.
/// </summary>
public sealed class FileInUseTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-inuse-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    // Answers "in use" questions from a script; the first answer also runs an action (closing the
    // file, as the user would before clicking Try Again).
    private sealed class InUseAnswers(Queue<InUseChoice> answers, Action? onFirstAsk = null) : IConflictResolver
    {
        public int Asked { get; private set; }

        public FileConflictChoice ResolveFile(FileConflict conflict) => FileConflictChoice.Skip;
        public FolderConflictChoice ResolveFolder(FolderConflict conflict) => FolderConflictChoice.Skip;
        public bool ConfirmPermanentReplace(string path) => false;

        public InUseChoice ResolveInUse(string path, bool move)
        {
            if (Asked++ == 0)
                onFirstAsk?.Invoke();
            return answers.Dequeue();
        }
    }

    [Fact]
    public void An_exclusively_open_file_is_locked_and_a_closed_one_is_not()
    {
        string file = Path.Combine(_root, "a.txt");
        File.WriteAllText(file, "x");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.True(FileInUse.IsLocked(file));
        Assert.False(FileInUse.IsLocked(file));
        Assert.False(FileInUse.IsLocked(Path.Combine(_root, "missing.txt")));
    }

    [Fact]
    public async Task Try_again_after_the_file_is_closed_moves_it()
    {
        string src = Path.Combine(_root, "src");
        string dest = Path.Combine(_root, "dest");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(dest);
        string file = Path.Combine(src, "report.docx");
        File.WriteAllText(file, "doc");

        FileStream open = new(file, FileMode.Open, FileAccess.Read, FileShare.None);
        InUseAnswers answers = new(new([InUseChoice.TryAgain]), onFirstAsk: open.Dispose);
        WindowsFileInfoProvider info = new();
        MoveFilesTo op = new(info, new WindowsFileIoHandler(info), [new FileEntry(file, LocalPathTools.Instance)], dest, answers, null);

        IResult result = await op.InvokeAsync(ProgressReporter.None, CancellationToken.None);
        open.Dispose();

        Assert.True(result.IsOk, string.Join("; ", result.Errors));
        Assert.Equal(1, answers.Asked);
        Assert.True(File.Exists(Path.Combine(dest, "report.docx")));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task Skip_leaves_the_file_where_it_is()
    {
        string src = Path.Combine(_root, "src");
        string dest = Path.Combine(_root, "dest");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(dest);
        string file = Path.Combine(src, "report.docx");
        File.WriteAllText(file, "doc");

        using FileStream open = new(file, FileMode.Open, FileAccess.Read, FileShare.None);
        InUseAnswers answers = new(new([InUseChoice.Skip]));
        WindowsFileInfoProvider info = new();
        MoveFilesTo op = new(info, new WindowsFileIoHandler(info), [new FileEntry(file, LocalPathTools.Instance)], dest, answers, null);

        IResult result = await op.InvokeAsync(ProgressReporter.None, CancellationToken.None);

        Assert.True(result.IsOk);
        Assert.Equal(1, answers.Asked);
        Assert.False(File.Exists(Path.Combine(dest, "report.docx")));
    }
}
