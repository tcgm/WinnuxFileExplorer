using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

public sealed class CreateLinkTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-links-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Each_new_link_gets_the_next_free_name()
    {
        string file = Path.Combine(_root, "report.txt");
        string dir = Directory.CreateDirectory(Path.Combine(_root, "Photos")).FullName;
        File.WriteAllText(file, "x");
        LinuxShellHandler shell = new();

        for (int i = 0; i < 3; i++)
        {
            Assert.True(shell.CreateFileLink(file).IsOk);
            Assert.True(shell.CreateDirectoryLink(dir).IsOk);
        }

        string[] names = Directory.EnumerateFileSystemEntries(_root).Select(Path.GetFileName).Order().ToArray()!;
        Assert.Equal(
            ["Photos", "Photos - link", "Photos - link (2)", "Photos - link (3)", "report - link (2).txt", "report - link (3).txt", "report - link.txt", "report.txt"],
            names
        );
    }
}
