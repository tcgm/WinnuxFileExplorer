using FileSurfer.Core.Models;
using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

public sealed class PermissionsRecursiveTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-perms-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    private static int Mode(string path) => (int)File.GetUnixFileMode(path);

    private static int Oct(string s) => Convert.ToInt32(s, 8);

    [Fact]
    public void Contents_get_smart_execute_and_links_are_left_alone()
    {
        if (OperatingSystem.IsWindows())
            return;
        string folder = Path.Combine(_root, "folder");
        string sub = Path.Combine(folder, "sub");
        Directory.CreateDirectory(sub);
        string data = Path.Combine(folder, "notes.txt");
        string script = Path.Combine(sub, "run.sh");
        string outside = Path.Combine(_root, "outside.txt");
        File.WriteAllText(data, "x");
        File.WriteAllText(script, "#!/bin/sh");
        File.WriteAllText(outside, "x");
        File.SetUnixFileMode(data, (UnixFileMode)Oct("644"));
        File.SetUnixFileMode(script, (UnixFileMode)Oct("755"));
        File.SetUnixFileMode(sub, (UnixFileMode)Oct("777"));
        File.SetUnixFileMode(outside, (UnixFileMode)Oct("644"));
        File.CreateSymbolicLink(Path.Combine(folder, "link.txt"), outside);

        (IResult result, IReadOnlyList<(string Path, int Mode)> before) =
            LinuxPropertiesVmFactory.SetPermissionsRecursive(folder, UnixPermissions.Parse("rwxr-x---"));

        Assert.True(result.IsOk, string.Join("; ", result.Errors));
        Assert.Equal(Oct("750"), Mode(folder));
        Assert.Equal(Oct("750"), Mode(sub));
        Assert.Equal(Oct("640"), Mode(data));   // a data file doesn't become a program
        Assert.Equal(Oct("750"), Mode(script));
        Assert.Equal(Oct("644"), Mode(outside)); // the link's target is untouched
        Assert.Contains(before, b => b.Path == data && b.Mode == Oct("644"));
    }
}
