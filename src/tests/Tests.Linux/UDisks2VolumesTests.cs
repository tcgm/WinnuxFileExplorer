using System.Text;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Linux.Services.Shell;
using Props = FileSurfer.Linux.Services.Shell.UDisks2Volumes.Properties;

namespace Tests.Linux;

public class UDisks2VolumesTests
{
    private const string Blocks = "/org/freedesktop/UDisks2/block_devices/";
    private const string Drives = "/org/freedesktop/UDisks2/drives/";

    private static byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s + "\0");

    private static Dictionary<string, Props> Block(
        string drive,
        string label = "",
        string? mount = null,
        bool system = false,
        bool ignore = false,
        ulong size = 32_000_000_000
    ) =>
        new()
        {
            [UDisks2Volumes.BlockInterface] = new Props(
                new()
                {
                    ["Drive"] = Drives + drive,
                    ["IdLabel"] = label,
                    ["HintSystem"] = system,
                    ["HintIgnore"] = ignore,
                    ["Size"] = size,
                    ["Device"] = Bytes("/dev/x"),
                }
            ),
            [UDisks2Volumes.FilesystemInterface] = new Props(
                new() { ["MountPoints"] = mount is null ? new List<byte[]>() : new List<byte[]> { Bytes(mount) } }
            ),
        };

    private static Dictionary<string, Props> Drive(
        bool removable = false,
        bool ejectable = false,
        bool powerOff = false,
        bool optical = false
    ) =>
        new()
        {
            [UDisks2Volumes.DriveInterface] = new Props(
                new()
                {
                    ["Removable"] = removable,
                    ["MediaRemovable"] = removable,
                    ["Ejectable"] = ejectable,
                    ["CanPowerOff"] = powerOff,
                    ["Optical"] = optical,
                }
            ),
        };

    private static readonly Dictionary<string, Dictionary<string, Props>> Tree = new()
    {
        [Drives + "nvme"] = Drive(),
        [Blocks + "nvme0n1p1"] = Block("nvme", mount: "/boot/efi", system: true, size: 512_000_000),
        [Blocks + "nvme0n1p2"] = Block("nvme", mount: "/", system: true),
        [Blocks + "nvme0n1p3"] = Block("nvme", label: "Windows", system: true), // unmounted, internal
        [Blocks + "nvme0n1p4"] = Block("nvme", label: "Recovery", ignore: true),
        [Drives + "usb"] = Drive(removable: true, powerOff: true),
        [Blocks + "sda1"] = Block("usb", label: "STICK", mount: "/run/media/me/STICK"),
        [Drives + "card"] = Drive(removable: true, ejectable: true),
        [Blocks + "mmcblk0p1"] = Block("card", size: 64_000_000_000), // unmounted, unlabeled
        [Drives + "dvd"] = Drive(removable: true, ejectable: true, optical: true),
        [Blocks + "sr0"] = Block("dvd", label: "HOLIDAY", mount: "/run/media/me/HOLIDAY"),
        [Blocks + "loop0"] = new() { [UDisks2Volumes.BlockInterface] = new Props(new() { ["Size"] = 1UL }) }, // no filesystem
    };

    private static readonly List<VolumeInfo> Volumes = UDisks2Volumes.Select(Tree);

    private static VolumeInfo ById(string id) => Volumes.Single(v => v.Id == Blocks + id);

    [Fact]
    public void RootFirst_NamedFileSystem() =>
        Assert.Equal(("File System", "/"), (Volumes[0].Name, Volumes[0].MountPoint));

    [Fact]
    public void HidesBootIgnoredAndUnmountedSystemVolumes()
    {
        Assert.DoesNotContain(Volumes, v => v.Id.EndsWith("nvme0n1p1")); // /boot/efi
        Assert.DoesNotContain(Volumes, v => v.Id.EndsWith("nvme0n1p3")); // unmounted internal
        Assert.DoesNotContain(Volumes, v => v.Id.EndsWith("nvme0n1p4")); // HintIgnore
        Assert.DoesNotContain(Volumes, v => v.Id.EndsWith("loop0")); // no filesystem
        Assert.Equal(4, Volumes.Count);
    }

    [Fact]
    public void UnmountedRemovableMedia_IsListedWithGeneratedName()
    {
        VolumeInfo card = ById("mmcblk0p1");
        Assert.False(card.IsMounted);
        Assert.Equal("64 GB Volume", card.Name);
        Assert.True(card.CanEject);
    }

    [Fact]
    public void UsbStick_CanBeSafelyRemoved()
    {
        VolumeInfo stick = ById("sda1");
        Assert.Equal("/run/media/me/STICK", stick.MountPoint);
        Assert.True(stick.IsRemovable);
        Assert.True(stick.CanEject); // via PowerOff
        Assert.True(stick.CanUnmount);
    }

    [Fact]
    public void Disc_IsOpticalAndEjectable()
    {
        VolumeInfo dvd = ById("sr0");
        Assert.True(dvd.IsOptical);
        Assert.True(dvd.CanEject);
    }

    [Fact]
    public void RootCannotBeUnmountedOrEjected()
    {
        Assert.False(Volumes[0].CanUnmount);
        Assert.False(Volumes[0].CanEject);
    }

    [Fact]
    public void DecodeByteString_StopsAtNul() =>
        Assert.Equal("/dev/sda1", UDisks2Volumes.DecodeByteString(Bytes("/dev/sda1")));
}
