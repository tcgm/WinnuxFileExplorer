using FileSurfer.Core.Models;
using FileSurfer.Core.ViewModels;
using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

/// <summary>
/// The Linux property sheet: recursive size and permission changes.
/// </summary>
public sealed class LinuxPropertiesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-props-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    private string P(params string[] parts) => Path.Combine([_root, .. parts]);

    [Fact]
    public void Measures_the_tree_without_following_links()
    {
        if (OperatingSystem.IsWindows())
            return;

        Directory.CreateDirectory(P("tree", "sub"));
        File.WriteAllBytes(P("tree", "a.bin"), new byte[1000]);
        File.WriteAllBytes(P("tree", "sub", "b.bin"), new byte[3000]);
        Directory.CreateSymbolicLink(P("tree", "loop"), P("tree"));

        SizeMeasurement m = LinuxPropertiesVmFactory.MeasureTree(P("tree"), CancellationToken.None);

        Assert.Equal(3, m.Files); // a.bin, b.bin and the link itself
        Assert.Equal(1, m.Folders);
        Assert.InRange(m.Bytes, 4000, 4000 + 200); // plus the link's own length
        Assert.True(m.BytesOnDisk > 0);
    }

    [Fact]
    public void Measuring_stops_when_cancelled()
    {
        Directory.CreateDirectory(P("tree"));
        using CancellationTokenSource cts = new();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => LinuxPropertiesVmFactory.MeasureTree(P("tree"), cts.Token));
    }

    [Fact]
    public void Setting_permissions_changes_only_the_rwx_bits()
    {
        if (OperatingSystem.IsWindows())
            return;

        string file = P("script.sh");
        File.WriteAllText(file, "#!/bin/sh");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.SetGroup);

        IResult result = LinuxPropertiesVmFactory.SetPermissions(file, UnixPermissions.Parse("rwxr-x---"));

        Assert.True(result.IsOk);
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.SetGroup,
            File.GetUnixFileMode(file)
        );
    }

    [Fact]
    public void Setting_permissions_on_a_missing_file_is_an_error() =>
        Assert.False(LinuxPropertiesVmFactory.SetPermissions(P("missing"), UnixPermissions.Parse("rw-r--r--")).IsOk);
}
