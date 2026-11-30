using FileSurfer.Linux.Models.FileInformation;
using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

public sealed class DotHiddenFileTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-hidden-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Update_adds_and_removes_names_keeping_the_rest()
    {
        Assert.Equal("a\nb\nc\n", DotHiddenFile.Update("a\nb\n", ["c", "a"], hidden: true));
        Assert.Equal("b\n", DotHiddenFile.Update("a\r\nb\n", ["a"], hidden: false));
        Assert.Equal(string.Empty, DotHiddenFile.Update("a\n", ["a"], hidden: false));
    }

    [Fact]
    public void Hiding_lists_the_item_and_the_provider_sees_it()
    {
        string file = Path.Combine(_root, "photo.jpg");
        string dir = Directory.CreateDirectory(Path.Combine(_root, "Old stuff")).FullName;
        File.WriteAllText(file, "x");
        LinuxFileInfoProvider info = new(new LinuxShellHandler());
        DotHiddenFile hidden = new();

        Assert.False(info.IsHidden(file, false));
        Assert.True(hidden.SetHidden([file, dir], true).IsOk);
        Assert.True(info.IsHidden(file, false));
        Assert.True(info.IsHidden(dir + "/", true));
        Assert.Equal("photo.jpg\nOld stuff\n", File.ReadAllText(Path.Combine(_root, ".hidden")));

        Assert.True(hidden.SetHidden([file, dir], false).IsOk);
        Assert.False(info.IsHidden(file, false));
        Assert.False(File.Exists(Path.Combine(_root, ".hidden")));
    }

    [Fact]
    public void Dot_files_stay_hidden() =>
        Assert.True(new LinuxFileInfoProvider(new LinuxShellHandler()).IsHidden(Path.Combine(_root, ".config"), true));
}
