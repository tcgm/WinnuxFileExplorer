using FileSurfer.Windows.Services.Shell;

namespace Tests.Windows;

public sealed class HiddenAttributeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-hide-").FullName;

    public void Dispose()
    {
        foreach (string path in Directory.EnumerateFileSystemEntries(_root))
            File.SetAttributes(path, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    [Fact]
    public void Hides_and_shows_files_and_folders()
    {
        string file = Path.Combine(_root, "a.txt");
        File.WriteAllText(file, "x");
        string dir = Directory.CreateDirectory(Path.Combine(_root, "sub")).FullName;
        HiddenAttribute hidden = new();

        Assert.True(hidden.SetHidden([file, dir], true).IsOk);
        Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.Hidden));
        Assert.True(File.GetAttributes(dir).HasFlag(FileAttributes.Hidden));

        Assert.True(hidden.SetHidden([file, dir], false).IsOk);
        Assert.False(File.GetAttributes(file).HasFlag(FileAttributes.Hidden));
        Assert.True(File.GetAttributes(dir).HasFlag(FileAttributes.Directory));
    }
}
