using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.Services.FileOperations.Undoable;
using Mocks;
using Mocks.Models;
using Mocks.Services;

namespace Tests.Core.ServiceTests;

public class ClipboardManagerTests
{
    [Fact]
    public async Task CopyAsync_Remote_ClearsClipboard()
    {
        MockClipboardProxy proxy = new();
        MockFileSystem remoteFs = new() { Local = false };
        MockFileSystem localFs = new() { Local = true };
        ClipboardManager manager = new(proxy, localFs);
        IFileSystemEntry[] entries = [];
        Location loc = new(remoteFs, "/");

        await manager.CopyAsync(entries, loc);

        Assert.Contains(proxy.Calls, c => c.Method == nameof(MockClipboardProxy.ClearAsync));
    }

    [Fact]
    public async Task CutAsync_Local_SetsClipboard()
    {
        MockClipboardProxy proxy = new();
        MockFileSystem fs = new() { Local = true };
        ClipboardManager manager = new(proxy, fs);
        IFileSystemEntry[] entries = [];
        Location loc = new(fs, "/");

        await manager.CutAsync(entries, loc);

        Assert.Contains(
            proxy.Calls,
            c => c.Method == nameof(MockClipboardProxy.CopyToOsClipboardAsync)
        );
    }

    private sealed class FilesAndTextClipboard(IFileSystemEntry[] files) : MockClipboardProxy
    {
        public override Task<IFileSystemEntry[]?> TryGetFilesAsync() =>
            Task.FromResult<IFileSystemEntry[]?>(files);

        // File managers also offer the copied paths as text/plain.
        public override Task<string?> TryGetTextAsync() =>
            Task.FromResult<string?>(string.Join(Environment.NewLine, files.Select(f => f.PathToEntry)));
    }

    [Fact]
    public async Task PasteAsync_ExternalFilesWithTextAlternative_PastesFilesNotText()
    {
        MockFileIoHandler ioHandler = new();
        MockFileSystem fs = new()
        {
            Local = true,
            FileIoHandler = ioHandler,
            FileInfoProvider = new MockFileInfoProvider(),
        };
        FileEntry external = new("/other/app/a.txt", fs.FileInfoProvider.PathTools);
        ClipboardManager manager = new(new FilesAndTextClipboard([external]), fs);

        ValueResult<IUndoableFileOperation?> result = await manager.PasteAsync(
            new Location(fs, "/dest"),
            ProgressReporter.None,
            CancellationToken.None
        );

        Assert.True(result.IsOk);
        Assert.IsType<CopyFilesTo>(result.Value);
        Assert.DoesNotContain(
            ioHandler.Calls,
            c => c.Method == nameof(MockFileIoHandler.WriteFileStreamAsync)
        );
    }

    private sealed class BlockingMoveIo : MockFileIoHandler
    {
        public ManualResetEventSlim Entered { get; } = new();
        public ManualResetEventSlim Release { get; } = new();

        public override IResult MoveFileTo(string filePath, string destinationDir)
        {
            Entered.Set();
            Release.Wait(TimeSpan.FromSeconds(10));
            return base.MoveFileTo(filePath, destinationDir);
        }
    }

    [Fact]
    public async Task PasteAsync_CutFinishingLate_DoesNotClearNewerClipboard()
    {
        BlockingMoveIo io = new();
        MockFileSystem fs = new()
        {
            Local = true,
            FileIoHandler = io,
            FileInfoProvider = new MockFileInfoProvider(),
        };
        ClipboardManager manager = new(new MockClipboardProxy(), fs);
        IFileSystemEntry cutEntry = new FileEntry("/origin/cut.txt", fs.FileInfoProvider.PathTools);
        IFileSystemEntry copyEntry = new FileEntry("/origin/copy.txt", fs.FileInfoProvider.PathTools);

        await manager.CutAsync([cutEntry], new Location(fs, "/origin"));
        Task<ValueResult<IUndoableFileOperation?>> slowPaste = manager.PasteAsync(
            new Location(fs, "/dest"),
            ProgressReporter.None,
            CancellationToken.None
        );
        Assert.True(io.Entered.Wait(TimeSpan.FromSeconds(10)));

        // The user copies something else while the cut-paste is still running.
        await manager.CopyAsync([copyEntry], new Location(fs, "/origin"));
        io.Release.Set();
        Assert.True((await slowPaste).IsOk);

        ValueResult<IUndoableFileOperation?> next = await manager.PasteAsync(
            new Location(fs, "/dest2"),
            ProgressReporter.None,
            CancellationToken.None
        );
        Assert.True(next.IsOk);
        Assert.IsType<CopyFilesTo>(next.Value);
    }

    [Fact]
    public async Task CutAsync_PublishesTheCutToTheOsClipboard()
    {
        MockClipboardProxy proxy = new();
        MockFileSystem fs = new() { Local = true, FileInfoProvider = new MockFileInfoProvider() };
        ClipboardManager manager = new(proxy, fs);
        FileEntry entry = new("/origin/test.txt", fs.FileInfoProvider.PathTools);

        await manager.CutAsync([entry], new Location(fs, "/origin"));
        Assert.True(proxy.LastCut);
        await manager.CopyAsync([entry], new Location(fs, "/origin"));
        Assert.False(proxy.LastCut);
    }

    [Theory]
    [InlineData(true, typeof(MoveFilesTo))]
    [InlineData(false, typeof(CopyFilesTo))]
    [InlineData(null, typeof(CopyFilesTo))]
    public async Task PasteAsync_FilesAnotherAppCut_AreMoved(bool? cut, Type expected)
    {
        MockClipboardProxy proxy = new();
        MockFileSystem fs = new()
        {
            Local = true,
            FileIoHandler = new MockFileIoHandler(),
            FileInfoProvider = new MockFileInfoProvider(),
        };
        proxy.OsFiles = [new FileEntry("/elsewhere/a.txt", fs.FileInfoProvider.PathTools)];
        proxy.OsIsCut = cut;
        ClipboardManager manager = new(proxy, fs);

        ValueResult<IUndoableFileOperation?> result = await manager.PasteAsync(
            new Location(fs, "/dest"),
            ProgressReporter.None,
            CancellationToken.None
        );

        Assert.True(result.IsOk);
        Assert.IsType(expected, result.Value);
    }

    [Fact]
    public async Task PasteAsync_EmptyClipboard_ReturnsError()
    {
        MockClipboardProxy proxy = new();
        MockFileSystem fs = new();
        ClipboardManager manager = new(proxy, fs);
        Location dest = new(fs, "/dest");

        ValueResult<IUndoableFileOperation?> result = await manager.PasteAsync(
            dest,
            ProgressReporter.None,
            CancellationToken.None
        );

        Assert.False(result.IsOk);
    }

    [Fact]
    public async Task PasteAsync_SameFsCopy_ReturnsCopyFilesTo()
    {
        MockClipboardProxy proxy = new();
        MockFileIoHandler ioHandler = new();
        MockFileSystem fs = new()
        {
            Local = true,
            FileIoHandler = ioHandler,
            FileInfoProvider = new MockFileInfoProvider(),
        };
        ClipboardManager manager = new(proxy, fs);
        FileEntry entry = new("/origin/test.txt", fs.FileInfoProvider.PathTools);
        IFileSystemEntry[] entries = [entry];
        Location originLoc = new(fs, "/origin");
        Location destLoc = new(fs, "/dest");

        await manager.CopyAsync(entries, originLoc);
        ValueResult<IUndoableFileOperation?> result = await manager.PasteAsync(
            destLoc,
            ProgressReporter.None,
            CancellationToken.None
        );

        Assert.True(result.IsOk);
        Assert.IsType<CopyFilesTo>(result.Value);
    }

    [Fact]
    public async Task PasteAsync_SameFsCopyToSameDir_ReturnsDuplicateFiles()
    {
        MockClipboardProxy proxy = new();
        MockFileIoHandler ioHandler = new();
        MockFileSystem fs = new()
        {
            Local = true,
            FileIoHandler = ioHandler,
            FileInfoProvider = new MockFileInfoProvider(),
        };
        ClipboardManager manager = new(proxy, fs);
        FileEntry entry = new("/same/test.txt", fs.FileInfoProvider.PathTools);
        IFileSystemEntry[] entries = [entry];
        Location sameLoc = new(fs, "/same");

        await manager.CopyAsync(entries, sameLoc);
        ValueResult<IUndoableFileOperation?> result = await manager.PasteAsync(
            sameLoc,
            ProgressReporter.None,
            CancellationToken.None
        );

        Assert.True(result.IsOk);
        Assert.IsType<DuplicateFiles>(result.Value);
    }

    [Fact]
    public async Task PasteAsync_SameFsCutToDifferentDir_ReturnsMoveFilesTo()
    {
        MockClipboardProxy proxy = new();
        MockFileIoHandler ioHandler = new();
        MockFileSystem fs = new()
        {
            Local = true,
            FileIoHandler = ioHandler,
            FileInfoProvider = new MockFileInfoProvider(),
        };
        ClipboardManager manager = new(proxy, fs);
        FileEntry entry = new("/origin/test.txt", fs.FileInfoProvider.PathTools);
        IFileSystemEntry[] entries = [entry];
        Location originLoc = new(fs, "/origin");
        Location destLoc = new(fs, "/dest");

        await manager.CutAsync(entries, originLoc);
        ValueResult<IUndoableFileOperation?> result = await manager.PasteAsync(
            destLoc,
            ProgressReporter.None,
            CancellationToken.None
        );

        Assert.True(result.IsOk);
        Assert.IsType<MoveFilesTo>(result.Value);
    }

    [Fact]
    public async Task PasteAsync_SameFsCutToSameDir_ReturnsError()
    {
        MockClipboardProxy proxy = new();
        MockFileIoHandler ioHandler = new();
        MockFileSystem fs = new()
        {
            Local = true,
            FileIoHandler = ioHandler,
            FileInfoProvider = new MockFileInfoProvider(),
        };
        ClipboardManager manager = new(proxy, fs);
        FileEntry entry = new("/same/test.txt", fs.FileInfoProvider.PathTools);
        IFileSystemEntry[] entries = [entry];
        Location sameLoc = new(fs, "/same");

        await manager.CutAsync(entries, sameLoc);
        ValueResult<IUndoableFileOperation?> result = await manager.PasteAsync(
            sameLoc,
            ProgressReporter.None,
            CancellationToken.None
        );

        Assert.False(result.IsOk);
    }

    [Fact]
    public async Task PasteAsync_DifferentFsCopy_UploadFiles()
    {
        MockClipboardProxy proxy = new();
        MockFileIoHandler originIoHandler = new();
        MockFileIoHandler destIoHandler = new();
        MockFileSystem originFs = new()
        {
            Local = true,
            FileIoHandler = originIoHandler,
            FileInfoProvider = new MockFileInfoProvider(),
        };
        MockFileSystem destFs = new()
        {
            Local = true,
            FileIoHandler = destIoHandler,
            FileInfoProvider = new MockFileInfoProvider(),
        };
        ClipboardManager manager = new(proxy, originFs);
        FileEntry entry = new("/origin/test.txt", originFs.FileInfoProvider.PathTools);
        IFileSystemEntry[] entries = [entry];
        Location originLoc = new(originFs, "/origin");
        Location destLoc = new(destFs, "/dest");

        await manager.CopyAsync(entries, originLoc);
        ValueResult<IUndoableFileOperation?> result = await manager.PasteAsync(
            destLoc,
            ProgressReporter.None,
            CancellationToken.None
        );

        Assert.True(result.IsOk);
        Assert.IsType<TransferAcrossFileSystems>(result.Value); // undoable
    }

    [Fact]
    public async Task PasteAsync_CutAfterSuccess_ClearsClipboard()
    {
        MockClipboardProxy proxy = new();
        MockFileIoHandler ioHandler = new();
        MockFileSystem fs = new()
        {
            Local = true,
            FileIoHandler = ioHandler,
            FileInfoProvider = new MockFileInfoProvider(),
        };
        ClipboardManager manager = new(proxy, fs);
        FileEntry entry = new("/origin/test.txt", fs.FileInfoProvider.PathTools);
        IFileSystemEntry[] entries = [entry];
        Location originLoc = new(fs, "/origin");
        Location destLoc = new(fs, "/dest");

        await manager.CutAsync(entries, originLoc);
        await manager.PasteAsync(destLoc, ProgressReporter.None, CancellationToken.None);
        int clearCalls = proxy.Calls.Count(c => c.Method == nameof(MockClipboardProxy.ClearAsync));

        Assert.True(clearCalls >= 1);
    }

    [Fact]
    public async Task PasteAsync_SecondPasteAfterCut_ReturnsError()
    {
        MockClipboardProxy proxy = new();
        MockFileIoHandler ioHandler = new();
        MockFileSystem fs = new()
        {
            Local = true,
            FileIoHandler = ioHandler,
            FileInfoProvider = new MockFileInfoProvider(),
        };
        ClipboardManager manager = new(proxy, fs);
        FileEntry entry = new("/origin/test.txt", fs.FileInfoProvider.PathTools);
        IFileSystemEntry[] entries = [entry];
        Location originLoc = new(fs, "/origin");
        Location destLoc = new(fs, "/dest");

        await manager.CutAsync(entries, originLoc);
        await manager.PasteAsync(destLoc, ProgressReporter.None, CancellationToken.None);

        ValueResult<IUndoableFileOperation?> result2 = await manager.PasteAsync(
            destLoc,
            ProgressReporter.None,
            CancellationToken.None
        );

        Assert.False(result2.IsOk);
    }
}
