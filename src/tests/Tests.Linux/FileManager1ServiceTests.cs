using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

public class FileManager1ServiceTests
{
    [Theory]
    [InlineData("io.github.tcgm.WinnuxExplorer.desktop", true)]
    [InlineData("winnuxexplorer.desktop", true)]
    [InlineData("org.gnome.Nautilus.desktop", false)]
    [InlineData(null, false)]
    public void Claims_the_bus_name_only_as_default_file_manager(string? defaultId, bool expected) =>
        Assert.Equal(expected, FileManager1Service.IsWinnux(defaultId));

    [Fact]
    public void Not_the_default_means_no_service() =>
        Assert.Null(FileManager1Service.StartIfDefault(null!, () => "org.kde.dolphin.desktop"));
}
