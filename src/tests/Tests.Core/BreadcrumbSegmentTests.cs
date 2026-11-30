using FileSurfer.Core.ViewModels;

namespace Tests.Core;

public class BreadcrumbSegmentTests
{
    private static string Flat(string path) =>
        string.Join(" | ", BreadcrumbSegment.FromPath(path).Select(s => $"{s.Index}:{s.Name}={s.FullPath}"));

    [Fact]
    public void Linux_paths() =>
        Assert.Equal("0:/=/ | 1:home=/home | 2:ana=/home/ana", Flat("/home/ana"));

    [Fact]
    public void Drive_paths_number_their_segments_in_order() =>
        Assert.Equal(@"0:C:\=C:\ | 1:Users=C:\Users | 2:ana=C:\Users\ana", Flat(@"C:\Users\ana"));

    [Fact]
    public void Network_paths_start_with_the_share() =>
        Assert.Equal(@"0:\\nas\media=\\nas\media\ | 1:Movies=\\nas\media\Movies | 2:2026=\\nas\media\Movies\2026", Flat(@"\\nas\media\Movies\2026"));

    [Fact]
    public void A_bare_server_or_nothing_gives_no_segments()
    {
        Assert.Empty(BreadcrumbSegment.FromPath(@"\\nas"));
        Assert.Empty(BreadcrumbSegment.FromPath(""));
    }
}
