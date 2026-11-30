using FileSurfer.Core.Models;
using FileSurfer.Core.ViewModels;

namespace Tests.Core;

public class DetailsColumnsTests
{
    [Fact]
    public void Widths_and_shown_columns_round_trip()
    {
        DetailsColumns saved = new() { Name = 400, Size = 120, ShowType = false };
        DetailsColumnWidths widths = new();
        widths.Restore(saved);
        Assert.Equal(saved, widths.Snapshot());
        Assert.False(widths.ShowType);
    }

    [Fact]
    public void Restored_widths_keep_the_minimum()
    {
        DetailsColumnWidths widths = new();
        widths.Restore(new DetailsColumns { Name = 5 });
        Assert.Equal(DetailsColumnWidths.MinWidth, widths.Name);
    }
}
