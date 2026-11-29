using FileSurfer.Core.Models;
using FileSurfer.Windows.Services.Shell;

namespace Tests.Windows;

public sealed class PasteShortcutTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-lnk-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void CreateLinkIn_CreatesShortcutInDestination_AndNumbersCollisions()
    {
        string target = Path.Combine(_root, "report.txt");
        File.WriteAllText(target, "x");
        string dest = Directory.CreateDirectory(Path.Combine(_root, "dest")).FullName;
        WindowsShellHandler shell = new();

        IResult first = shell.CreateLinkIn(target, dest);
        IResult second = shell.CreateLinkIn(target, dest);

        Assert.True(first.IsOk, string.Join("; ", first.Errors));
        Assert.True(second.IsOk, string.Join("; ", second.Errors));
        Assert.True(File.Exists(Path.Combine(dest, "report.txt - Shortcut.lnk")));
        Assert.True(File.Exists(Path.Combine(dest, "report.txt - Shortcut (2).lnk")));
    }
}
