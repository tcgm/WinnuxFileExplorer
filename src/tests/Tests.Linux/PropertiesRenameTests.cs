using FileSurfer.Core.Models;
using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

public sealed class PropertiesRenameTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("winnux-rename-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Renames_a_file()
    {
        string file = Path.Combine(_dir, "a.txt");
        File.WriteAllText(file, "x");

        IResult result = LinuxPropertiesVmFactory.RenameEntry(file, "b.txt", isDirectory: false);

        Assert.True(result.IsOk);
        Assert.False(File.Exists(file));
        Assert.Equal("x", File.ReadAllText(Path.Combine(_dir, "b.txt")));
    }

    [Fact]
    public void Renames_a_folder()
    {
        string folder = Path.Combine(_dir, "old");
        Directory.CreateDirectory(folder);

        Assert.True(LinuxPropertiesVmFactory.RenameEntry(folder, "new", isDirectory: true).IsOk);
        Assert.True(Directory.Exists(Path.Combine(_dir, "new")));
    }

    [Fact]
    public void Never_overwrites_an_existing_item()
    {
        string a = Path.Combine(_dir, "a.txt");
        string b = Path.Combine(_dir, "b.txt");
        File.WriteAllText(a, "a");
        File.WriteAllText(b, "b");

        Assert.False(LinuxPropertiesVmFactory.RenameEntry(a, "b.txt", isDirectory: false).IsOk);
        Assert.Equal("b", File.ReadAllText(b));
        Assert.True(File.Exists(a));
    }

    [Theory]
    [InlineData("sub/x.txt")]
    [InlineData("..")]
    [InlineData("")]
    public void Refuses_names_that_would_move_the_item(string name)
    {
        string a = Path.Combine(_dir, "a.txt");
        File.WriteAllText(a, "a");

        Assert.False(LinuxPropertiesVmFactory.RenameEntry(a, name, isDirectory: false).IsOk);
        Assert.True(File.Exists(a));
    }
}
