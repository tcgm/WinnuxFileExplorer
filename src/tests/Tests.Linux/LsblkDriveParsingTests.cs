using FileSurfer.Core.Models;
using FileSurfer.Linux.Models.FileInformation;

namespace Tests.Linux;

public class LsblkDriveParsingTests
{
    // Shape of `lsblk -Jnbpo LABEL,MOUNTPOINT,SIZE,TYPE`: partitions nest under their disk in
    // "children", and LUKS/LVM volumes nest one level deeper.
    private const string Sample = """
        {
           "blockdevices": [
              {"name":"/dev/nvme0n1", "label":null, "mountpoint":null, "size":512110190592, "type":"disk",
                 "children": [
                    {"name":"/dev/nvme0n1p1", "label":null, "mountpoint":"/boot/efi", "size":536870912, "type":"part"},
                    {"name":"/dev/nvme0n1p2", "label":null, "mountpoint":"/", "size":107374182400, "type":"part"},
                    {"name":"/dev/nvme0n1p3", "label":"swap", "mountpoint":"[SWAP]", "size":8589934592, "type":"part"},
                    {"name":"/dev/nvme0n1p4", "label":null, "mountpoint":null, "size":395000000000, "type":"part",
                       "children": [
                          {"name":"/dev/mapper/home", "label":null, "mountpoint":"/home", "size":394000000000, "type":"crypt"}
                       ]
                    }
                 ]
              },
              {"name":"/dev/sda", "label":null, "mountpoint":null, "size":2000398934016, "type":"disk",
                 "children": [
                    {"name":"/dev/sda1", "label":"Data", "mountpoint":"/mnt/data", "size":2000397885440, "type":"part"},
                    {"name":"/dev/sda2", "label":"Unmounted", "mountpoint":null, "size":1048576, "type":"part"}
                 ]
              },
              {"name":"/dev/sdb", "label":"STICK", "mountpoint":"/run/media/user/STICK", "size":15997075456, "type":"disk"},
              {"name":"/dev/sr0", "label":"DVD_VIDEO", "mountpoint":"/run/media/user/DVD_VIDEO", "size":4700000000, "type":"rom"},
              {"name":"/dev/loop0", "label":null, "mountpoint":"/snap/core22/1380", "size":77492224, "type":"loop"}
           ]
        }
        """;

    private static readonly DriveEntryInfo[] Drives = LinuxFileInfoProvider.ParseLsblkDrives(Sample);

    private static string[] Paths => Drives.Select(d => d.PathToEntry).ToArray();

    [Fact]
    public void FindsNestedPartitions() => Assert.Contains("/mnt/data", Paths);

    [Fact]
    public void FindsVolumesNestedInsideLuks() => Assert.Contains("/home", Paths);

    [Fact]
    public void FindsWholeDiskAndOpticalMedia()
    {
        Assert.Contains("/run/media/user/STICK", Paths);
        Assert.Contains("/run/media/user/DVD_VIDEO", Paths);
    }

    [Fact]
    public void RootComesFirstAndUnlabeledRootGetsAName()
    {
        Assert.Equal("/", Drives[0].PathToEntry);
        Assert.Equal("File System", Drives[0].Name);
    }

    [Fact]
    public void UnlabeledVolumeIsNamedAfterItsMountFolder() =>
        Assert.Equal("home", Drives.Single(d => d.PathToEntry == "/home").Name);

    [Fact]
    public void SkipsSwapBootLoopAndUnmounted()
    {
        Assert.DoesNotContain("[SWAP]", Paths);
        Assert.DoesNotContain("/boot/efi", Paths);
        Assert.DoesNotContain("/snap/core22/1380", Paths);
        Assert.DoesNotContain(Drives, d => d.Name == "Unmounted");
        Assert.Equal(5, Drives.Length);
    }

    [Fact]
    public void InvalidJson_ReturnsEmpty() => Assert.Empty(LinuxFileInfoProvider.ParseLsblkDrives("not json"));
}
