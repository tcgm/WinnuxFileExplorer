using FileSurfer.Core.Models;
using FileSurfer.Linux.Models.FileInformation;

namespace Tests.Linux;

public class GvfsMountsTests
{
    [Theory]
    [InlineData("smb-share:server=nas,share=media", "media on nas")]
    [InlineData("smb-share:domain=WORK,server=fs01,share=Team%20Docs,user=ana", "Team Docs on fs01")]
    [InlineData("smb-server:server=nas", "Windows shares on nas")]
    [InlineData("sftp:host=build.example.com,user=ana", "ana on build.example.com")]
    [InlineData("sftp:host=box", "box")]
    [InlineData("davs:host=cloud.example.com,ssl=true,user=me", "me on cloud.example.com")]
    [InlineData("mtp:host=SAMSUNG_Android_R58M12345XY", "SAMSUNG Android")]
    [InlineData("gphoto2:host=Canon_EOS_200D", "Canon EOS 200D")]
    [InlineData("google-drive:host=gmail.com,user=ana", "Google Drive")]
    [InlineData("weird", "weird")]
    public void Names_read_like_the_desktops(string mount, string expected) =>
        Assert.Equal(expected, GvfsMounts.DisplayName(mount));

    [Fact]
    public void Lists_mounts_as_network_locations()
    {
        if (OperatingSystem.IsWindows())
            return; // ':' isn't allowed in Windows file names
        string root = Directory.CreateTempSubdirectory("winnux-gvfs-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "smb-share:server=nas,share=media"));
            Directory.CreateDirectory(Path.Combine(root, "sftp:host=box,user=ana"));

            IReadOnlyList<DriveEntryInfo> mounts = GvfsMounts.List(root);

            Assert.Equal(["ana on box", "media on nas"], mounts.Select(m => m.Name));
            Assert.All(mounts, m => Assert.True(m.IsNetwork));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void No_gvfs_means_no_locations() => Assert.Empty(GvfsMounts.List(null));
}
