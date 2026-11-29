using System.Globalization;
using FileSurfer.Core.Models;

namespace Tests.Core;

public class FileGroupingTests
{
    // Wednesday 25 Nov 2026; tests set a culture whose weeks start on Monday (23 Nov).
    private static readonly DateTime Now = new(2026, 11, 25, 15, 0, 0);

    private static string Title(GroupBy by, string name = "file.txt", bool dir = false, string type = "TXT File", long? size = 10, DateTime? modified = null) =>
        FileGrouping.KeyOf(by, name, dir, type, size, modified ?? Now, Now).Title;

    [Theory]
    [InlineData("apple.txt", "A - H")]
    [InlineData("Hotel", "A - H")]
    [InlineData("invoice.pdf", "I - P")]
    [InlineData("zebra", "Q - Z")]
    [InlineData("2026 report", "0 - 9")]
    [InlineData("_draft", "Other")]
    [InlineData("été", "Other")]
    public void Name(string name, string expected) => Assert.Equal(expected, Title(GroupBy.Name, name));

    [Theory]
    [InlineData(0, "Today")]
    [InlineData(-1, "Yesterday")]
    [InlineData(-2, "Earlier this week")] // Monday of the same week
    [InlineData(-5, "Last week")]
    [InlineData(-8, "Last week")]
    [InlineData(-15, "Earlier this month")]
    [InlineData(-40, "Last month")]
    [InlineData(-120, "Earlier this year")]
    [InlineData(-400, "A long time ago")]
    public void Date(int daysAgo, string expected)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("en-GB"); // weeks start on Monday
        try
        {
            Assert.Equal(expected, Title(GroupBy.Date, modified: Now.AddDays(daysAgo)));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData(0L, "Empty (0 KB)")]
    [InlineData(1024L, "Tiny (0 - 16 KB)")]
    [InlineData(500_000L, "Small (16 KB - 1 MB)")]
    [InlineData(50_000_000L, "Medium (1 - 128 MB)")]
    [InlineData(600_000_000L, "Large (128 MB - 1 GB)")]
    [InlineData(2_000_000_000L, "Huge (1 - 4 GB)")]
    [InlineData(10_000_000_000L, "Gigantic (> 4 GB)")]
    public void Size(long bytes, string expected) => Assert.Equal(expected, Title(GroupBy.Size, size: bytes));

    [Fact]
    public void FoldersGetTheirOwnGroups()
    {
        Assert.Equal("Folders", Title(GroupBy.Size, dir: true, size: null));
        Assert.Equal("File folder", Title(GroupBy.Type, dir: true, type: "Directory"));
        Assert.Equal("PNG File", Title(GroupBy.Type, type: "PNG File"));
    }

    [Fact]
    public void GroupOrderFollowsExplorer()
    {
        GroupKey today = FileGrouping.KeyOf(GroupBy.Date, "a", false, "", 1, Now, Now);
        GroupKey old = FileGrouping.KeyOf(GroupBy.Date, "a", false, "", 1, Now.AddYears(-3), Now);
        Assert.True(today.Order < old.Order);
    }
}
