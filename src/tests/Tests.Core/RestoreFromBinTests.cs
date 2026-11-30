using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations.Undoable;
using FileSurfer.Core.Services.Shell;

namespace Tests.Core;

public class RestoreFromBinTests
{
    private sealed class RecordingBin : IBinInteraction
    {
        public List<string> Calls { get; } = [];
        public IResult MoveFileToTrash(string filePath) { Calls.Add("trash " + filePath); return SimpleResult.Ok(); }
        public IResult MoveDirToTrash(string dirPath) { Calls.Add("trash-dir " + dirPath); return SimpleResult.Ok(); }
        public IResult RestoreFile(string originalFilePath) { Calls.Add("restore " + originalFilePath); return SimpleResult.Ok(); }
        public IResult RestoreDir(string originalDirPath) { Calls.Add("restore-dir " + originalDirPath); return SimpleResult.Ok(); }
        public IResult RestoreItem(TrashedItem item) { Calls.Add("restore-item " + item.ItemPath); return SimpleResult.Ok(); }
        public void Dispose() { }
    }

    [Fact]
    public async Task Restores_then_undo_trashes_again_and_redo_restores_by_path()
    {
        RecordingBin bin = new();
        TrashedItem[] items =
        [
            new("/trash/files/a.txt", "a.txt", "/home/ana/a.txt", DateTime.Now, false),
            new("/trash/files/Old", "Old", "/home/ana/Old", DateTime.Now, true),
        ];
        RestoreFromBin op = new(bin, items);

        Assert.True((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.True((await op.UndoAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.True((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);

        Assert.Equal(
            [
                "restore-item /trash/files/a.txt", "restore-item /trash/files/Old",
                "trash-dir /home/ana/Old", "trash /home/ana/a.txt",
                "restore /home/ana/a.txt", "restore-dir /home/ana/Old",
            ],
            bin.Calls
        );
    }
}
