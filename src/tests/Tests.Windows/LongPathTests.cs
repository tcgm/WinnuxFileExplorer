using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Windows.Services.FileOperations;

namespace Tests.Windows;

public sealed class LongPathTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-long-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Prefixes_only_long_paths()
    {
        Assert.Equal(@"C:\short\a.txt", CopyFileExCopier.LongPath(@"C:\short\a.txt"));
        string longPath = @"C:\" + new string('a', 300) + @"\b.txt";
        Assert.Equal(@"\\?\" + longPath, CopyFileExCopier.LongPath(longPath));
        string unc = @"\\server\share\" + new string('a', 300);
        Assert.Equal(@"\\?\UNC\server\share\" + new string('a', 300), CopyFileExCopier.LongPath(unc));
        Assert.Equal(@"\\?\" + longPath, CopyFileExCopier.LongPath(@"\\?\" + longPath));
    }

    [Fact]
    public void Copies_a_file_deeper_than_MAX_PATH()
    {
        string deep = _root;
        while (deep.Length < 300)
            deep = Path.Combine(deep, new string('d', 50));
        Directory.CreateDirectory(deep);
        string source = Path.Combine(deep, "source.txt");
        File.WriteAllText(source, "long");

        string target = Path.Combine(deep, "target.txt");
        CopyFileExCopier.Copy(source, target, ProgressReporter.None, CancellationToken.None);

        Assert.True(target.Length > 260);
        Assert.Equal("long", File.ReadAllText(target));
    }
}
