using FileSurfer.Core.Models;

namespace Tests.Windows;

public class KnownFoldersTests
{
    [Fact]
    public void Downloads_comes_from_the_shell()
    {
        string downloads = KnownFolders.Downloads;

        Assert.True(Path.IsPathRooted(downloads));
        Assert.True(Directory.Exists(downloads), downloads);
    }
}
