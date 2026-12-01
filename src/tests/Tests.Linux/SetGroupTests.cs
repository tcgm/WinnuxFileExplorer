using FileSurfer.Linux.Services.Shell;
using Mono.Unix;

namespace Tests.Linux;

public sealed class SetGroupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("winnux-group-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void The_users_groups_include_their_current_group()
    {
        if (OperatingSystem.IsWindows())
            return;
        IReadOnlyList<string> groups = LinuxPropertiesVmFactory.UserGroups();
        string current = new UnixGroupInfo(Mono.Unix.Native.Syscall.getegid()).GroupName;
        Assert.Contains(current, groups);
    }

    [Fact]
    public void A_file_can_be_given_one_of_the_users_groups()
    {
        if (OperatingSystem.IsWindows())
            return;
        string file = Path.Combine(_dir, "a.txt");
        File.WriteAllText(file, "x");
        string group = LinuxPropertiesVmFactory.UserGroups().Last();

        Assert.True(LinuxPropertiesVmFactory.SetGroup(file, group).IsOk);
        Assert.Equal(group, new UnixFileInfo(file).OwnerGroup.GroupName);
    }

    [Fact]
    public void An_unknown_group_is_an_error()
    {
        if (OperatingSystem.IsWindows())
            return;
        string file = Path.Combine(_dir, "a.txt");
        File.WriteAllText(file, "x");
        Assert.False(LinuxPropertiesVmFactory.SetGroup(file, "no-such-group-winnux").IsOk);
    }

    [Fact]
    public void The_group_really_changes_on_disk()
    {
        // Root may give a file any group; elsewhere this needs a second group of the user's.
        if (OperatingSystem.IsWindows() || Mono.Unix.Native.Syscall.geteuid() != 0)
            return;
        string other;
        try
        {
            other = new UnixGroupInfo("users").GroupName;
        }
        catch (ArgumentException)
        {
            return;
        }
        string file = Path.Combine(_dir, "b.txt");
        File.WriteAllText(file, "x");
        string original = new UnixFileInfo(file).OwnerGroup.GroupName;

        Assert.True(LinuxPropertiesVmFactory.SetGroup(file, other).IsOk);
        Assert.Equal(other, new UnixFileInfo(file).OwnerGroup.GroupName);
        Assert.True(LinuxPropertiesVmFactory.SetGroup(file, original).IsOk);
        Assert.Equal(original, new UnixFileInfo(file).OwnerGroup.GroupName);
    }
}
