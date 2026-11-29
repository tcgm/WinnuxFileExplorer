using System.Text;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Linux.Services.FileOperations;

namespace Tests.Linux;

/// <summary>
/// A failed transfer must never destroy a file that existed before the transfer started.
/// </summary>
public sealed class LinuxFileIoHandlerStreamWriteTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("winnux-tests-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private static FileTransferStream StreamOf(string name, string content) =>
        new(name, new MemoryStream(Encoding.UTF8.GetBytes(content)));

    [Fact]
    public async Task Write_OntoExistingFile_FailsAndLeavesItIntact()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "original");
        using FileTransferStream stream = StreamOf("a.txt", "incoming");

        IResult result = await new LinuxFileIoHandler().WriteFileStreamAsync(
            stream,
            _dir,
            ProgressReporter.None,
            CancellationToken.None
        );

        Assert.False(result.IsOk);
        Assert.True(File.Exists(path));
        Assert.Equal("original", File.ReadAllText(path));
    }

    [Fact]
    public async Task Write_WithOverwrite_ReplacesExistingFile()
    {
        string path = Path.Combine(_dir, "a.txt");
        File.WriteAllText(path, "original");
        using FileTransferStream stream = StreamOf("a.txt", "incoming");

        IResult result = await new LinuxFileIoHandler().WriteFileStreamAsync(
            stream,
            _dir,
            ProgressReporter.None,
            CancellationToken.None,
            overwrite: true
        );

        Assert.True(result.IsOk);
        Assert.Equal("incoming", File.ReadAllText(path));
    }

    [Fact]
    public async Task Write_NewFile_Succeeds()
    {
        using FileTransferStream stream = StreamOf("new.txt", "hello");

        IResult result = await new LinuxFileIoHandler().WriteFileStreamAsync(
            stream,
            _dir,
            ProgressReporter.None,
            CancellationToken.None
        );

        Assert.True(result.IsOk);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(_dir, "new.txt")));
    }
}
