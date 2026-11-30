using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

public class LinuxDriveToolsTests
{
    private static LinuxDriveTools With(params string[] installed) =>
        new(p => installed.Contains(p) ? "/usr/bin/" + p : null, mount => mount == "/media/ana/USB" ? "/dev/sdb1" : null);

    private static string? Flat((string Program, List<string> Args)? c) =>
        c is { } v ? string.Join(' ', [v.Program, .. v.Args]) : null;

    [Fact]
    public void Gnome_disks_opens_on_the_drive_and_its_format_dialog()
    {
        LinuxDriveTools tools = With("gnome-disks", "baobab");
        Assert.Equal("/usr/bin/gnome-disks --block-device /dev/sdb1", Flat(tools.DiskCommand("/media/ana/USB", format: false)));
        Assert.Equal("/usr/bin/gnome-disks --block-device /dev/sdb1 --format-device", Flat(tools.DiskCommand("/media/ana/USB", format: true)));
        Assert.Equal("/usr/bin/baobab /media/ana/USB", Flat(tools.CleanupCommand("/media/ana/USB")));
    }

    [Fact]
    public void Unknown_device_opens_the_utility_without_formatting()
    {
        LinuxDriveTools tools = With("gnome-disks");
        Assert.Equal("/usr/bin/gnome-disks", Flat(tools.DiskCommand("/somewhere", format: true)));
    }

    [Fact]
    public void Kde_tools_are_used_when_gnome_ones_are_missing()
    {
        LinuxDriveTools tools = With("partitionmanager", "filelight");
        Assert.Equal("/usr/bin/partitionmanager", Flat(tools.DiskCommand("/media/ana/USB", format: true)));
        Assert.Equal("/usr/bin/filelight /media/ana/USB", Flat(tools.CleanupCommand("/media/ana/USB")));
    }

    [Fact]
    public void Nothing_installed_hides_the_buttons()
    {
        LinuxDriveTools tools = With();
        Assert.False(tools.CanOptimize);
        Assert.False(tools.CanCleanup);
        Assert.False(tools.CanFormat);
        Assert.Null(tools.DiskCommand("/", format: false));
        Assert.False(tools.Format("/", 0).IsOk);
    }

    [Fact]
    public void Finds_the_device_in_mountinfo()
    {
        const string info =
            "22 1 259:2 / / rw,relatime shared:1 - ext4 /dev/nvme0n1p2 rw\n" +
            "60 22 0:50 / /run/user/1000/gvfs rw - fuse.gvfsd-fuse gvfsd-fuse rw\n" +
            "95 22 8:17 / /media/ana/My\\040USB rw,nosuid shared:50 - vfat /dev/sdb1 rw\n";
        Assert.Equal("/dev/nvme0n1p2", LinuxDriveTools.DeviceFromMountInfo(info, "/"));
        Assert.Equal("/dev/sdb1", LinuxDriveTools.DeviceFromMountInfo(info, "/media/ana/My USB/"));
        Assert.Null(LinuxDriveTools.DeviceFromMountInfo(info, "/run/user/1000/gvfs"));
        Assert.Null(LinuxDriveTools.DeviceFromMountInfo(info, "/mnt"));
    }
}
