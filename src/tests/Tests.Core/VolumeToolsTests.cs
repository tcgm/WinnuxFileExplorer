using FileSurfer.Core.Models;

namespace Tests.Core;

public class VolumeToolsTests
{
    private static readonly string[] Mounts = ["/", "/home", "/run/media/me/STICK", "/mnt/data"];

    [Theory]
    [InlineData("/home/me/Documents/a.txt", "/home")]
    [InlineData("/home", "/home")]
    [InlineData("/homework/x", "/")] // a prefix of the name only, not of the path
    [InlineData("/run/media/me/STICK/photos", "/run/media/me/STICK")]
    [InlineData("/etc/hosts", "/")]
    public void MountPointOf_PicksLongestContainingMount(string path, string expected) =>
        Assert.Equal(expected, VolumeTools.MountPointOf(path, Mounts));
}
