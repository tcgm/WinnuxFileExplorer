using FileSurfer.Linux.Models.FileInformation;

namespace Tests.Linux;

public class RecentlyUsedTests
{
    private const string Xbel = """
        <?xml version="1.0" encoding="UTF-8"?>
        <xbel version="1.0" xmlns:bookmark="http://www.freedesktop.org/standards/desktop-bookmarks">
          <bookmark href="file:///home/ana/Documents/old%20notes.txt" added="2026-01-01T10:00:00Z" modified="2026-01-01T10:00:00Z" visited="2026-01-01T10:00:00Z"/>
          <bookmark href="file:///home/ana/Pictures/cat.jpg" added="2026-03-01T10:00:00Z" modified="2026-03-01T10:00:00Z" visited="2026-11-20T08:00:00Z"/>
          <bookmark href="https://example.com/page" added="2026-12-01T10:00:00Z" modified="2026-12-01T10:00:00Z" visited="2026-12-01T10:00:00Z"/>
          <bookmark href="file:///home/ana/report.odt" added="2026-06-01T10:00:00Z" modified="2026-06-01T10:00:00Z" visited="2026-06-01T10:00:00Z"/>
        </xbel>
        """;

    [Fact]
    public void Lists_local_files_most_recently_used_first() =>
        Assert.Equal(
            ["/home/ana/Pictures/cat.jpg", "/home/ana/report.odt", "/home/ana/Documents/old notes.txt"],
            RecentlyUsed.Parse(Xbel)
        );

    [Fact]
    public void Broken_files_give_nothing() => Assert.Empty(RecentlyUsed.Parse("<xbel><bookmark"));
}
