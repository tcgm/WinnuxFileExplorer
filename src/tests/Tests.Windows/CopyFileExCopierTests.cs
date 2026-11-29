using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Windows.Services.FileOperations;

namespace Tests.Windows;

public class CopyFileExCopierTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winnux-cfe-" + Guid.NewGuid().ToString("N"));

    public CopyFileExCopierTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException) { }
    }

    private string MakeFile(string name, int bytes)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllBytes(path, Enumerable.Range(0, bytes).Select(i => (byte)i).ToArray());
        return path;
    }

    [Fact]
    public void Copies_reports_bytes_and_keeps_alternate_streams()
    {
        string src = MakeFile("a.bin", 2 * 1024 * 1024 + 5);
        File.WriteAllText(src + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        string dest = Path.Combine(_root, "b.bin");
        ProgressReporter reporter = new();

        CopyFileExCopier.Copy(src, dest, reporter, CancellationToken.None);

        Assert.Equal(File.ReadAllBytes(src), File.ReadAllBytes(dest));
        // CopyFileEx counts every stream, so the alternate stream adds a few bytes.
        Assert.InRange(reporter.DoneBytes, new FileInfo(src).Length, new FileInfo(src).Length + 100);
        Assert.Contains("ZoneId=3", File.ReadAllText(dest + ":Zone.Identifier"));
    }

    [Fact]
    public void Never_overwrites()
    {
        string src = MakeFile("a.bin", 10);
        string dest = MakeFile("b.bin", 3);

        Assert.Throws<IOException>(() => CopyFileExCopier.Copy(src, dest, new ProgressReporter(), CancellationToken.None));
        Assert.Equal(3, new FileInfo(dest).Length);
    }

    [Fact]
    public void Cancelled_copy_leaves_no_destination()
    {
        string src = MakeFile("a.bin", 1024);
        string dest = Path.Combine(_root, "b.bin");
        using CancellationTokenSource cts = new();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => CopyFileExCopier.Copy(src, dest, new ProgressReporter(), cts.Token));
        Assert.False(File.Exists(dest));
    }
}
