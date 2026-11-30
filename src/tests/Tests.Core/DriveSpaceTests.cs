using FileSurfer.Core.Models;

namespace Tests.Core;

public class DriveSpaceTests
{
    [Fact]
    public void Used_is_capacity_minus_free()
    {
        DriveSpace d = new("Local Disk", "ext4", 1000, 250);
        Assert.Equal(750, d.Used);
        Assert.Equal(0.75, d.UsedFraction);
    }

    [Fact]
    public void Slices_start_at_twelve_and_go_clockwise()
    {
        Assert.Equal("M 50,50 L 50,0 A 50,50 0 0,1 100,50 Z", new DriveSpace("", "", 100, 75).UsedSlice(100));
        Assert.Equal("M 50,50 L 50,0 A 50,50 0 1,1 0,50 Z", new DriveSpace("", "", 100, 25).UsedSlice(100));
    }

    [Fact]
    public void Empty_and_full_drives()
    {
        Assert.Equal(string.Empty, new DriveSpace("", "", 100, 100).UsedSlice(100));
        Assert.StartsWith("M 50,0 A", new DriveSpace("", "", 100, 0).UsedSlice(100));
        Assert.Equal(0, new DriveSpace("", "", 0, 0).UsedFraction);
    }
}
