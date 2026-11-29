using FileSurfer.Core.Models;
using FileSurfer.Linux.Services.FileOperations;

namespace Tests.Linux;

public sealed class LinuxFileIoHandlerMoveTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-move-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    private string MakeDir(params string[] parts)
    {
        string path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void MoveDir_MovesContents()
    {
        string src = MakeDir("src", "docs");
        File.WriteAllText(Path.Combine(src, "a.txt"), "a");
        string dest = MakeDir("dest");

        IResult result = new LinuxFileIoHandler().MoveDirTo(src, dest);

        Assert.True(result.IsOk);
        Assert.False(Directory.Exists(src));
        Assert.Equal("a", File.ReadAllText(Path.Combine(dest, "docs", "a.txt")));
    }

    [Fact]
    public void MoveDir_OntoExistingFolder_FailsAndTouchesNothing()
    {
        string src = MakeDir("src", "docs");
        File.WriteAllText(Path.Combine(src, "a.txt"), "new");
        string existing = MakeDir("dest", "docs");
        File.WriteAllText(Path.Combine(existing, "keep.txt"), "old");

        IResult result = new LinuxFileIoHandler().MoveDirTo(src, Path.Combine(_root, "dest"));

        Assert.False(result.IsOk);
        Assert.True(File.Exists(Path.Combine(src, "a.txt")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(existing, "keep.txt")));
        Assert.False(File.Exists(Path.Combine(existing, "a.txt")));
    }
}
