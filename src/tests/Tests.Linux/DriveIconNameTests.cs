using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Linux.Models.FileInformation;

namespace Tests.Linux;

public class DriveIconNameTests
{
    private static VolumeInfo Volume(bool removable, bool optical) =>
        new("id", "Disk", "/media/x", 1, true, true, removable, optical);

    [Fact]
    public void Optical_discs_removable_media_and_network_get_device_icons()
    {
        Assert.Equal("drive-optical", LinuxIconProvider.DriveIconName(new DriveEntryInfo(Volume(removable: true, optical: true))));
        Assert.Equal("drive-removable-media", LinuxIconProvider.DriveIconName(new DriveEntryInfo(Volume(removable: true, optical: false))));
        Assert.Equal("folder-remote", LinuxIconProvider.DriveIconName(new DriveEntryInfo("/run/user/1000/gvfs/smb-share:server=nas,share=media", "media on nas") { IsNetwork = true }));
    }

    [Fact]
    public void Ordinary_disks_keep_the_bundled_icon() =>
        Assert.Null(LinuxIconProvider.DriveIconName(new DriveEntryInfo(Volume(removable: false, optical: false))));
}
