using FileSurfer.Core.Models;

namespace Tests.Core;

public class UnixPermissionsContentTests
{
    private static readonly UnixPermissions Rwxr_x___ = UnixPermissions.Parse("rwxr-x---");

    [Fact]
    public void Folders_get_execute_as_chosen() =>
        Assert.Equal(Convert.ToInt32("750", 8), Rwxr_x___.ApplyToContent(Convert.ToInt32("777", 8), isDirectory: true));

    [Fact]
    public void Data_files_do_not_become_executable() =>
        Assert.Equal(Convert.ToInt32("640", 8), Rwxr_x___.ApplyToContent(Convert.ToInt32("644", 8), isDirectory: false));

    [Fact]
    public void Programs_keep_execute_as_chosen() =>
        Assert.Equal(Convert.ToInt32("750", 8), Rwxr_x___.ApplyToContent(Convert.ToInt32("700", 8), isDirectory: false));

    [Fact]
    public void Setuid_setgid_and_sticky_are_kept()
    {
        int mode = Convert.ToInt32("4755", 8);
        Assert.Equal(Convert.ToInt32("4750", 8), Rwxr_x___.ApplyToContent(mode, isDirectory: false));
    }
}
