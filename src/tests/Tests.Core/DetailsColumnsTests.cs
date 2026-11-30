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
    public void Columns_move_and_their_order_round_trips()
    {
        DetailsColumnWidths widths = new();
        widths.MoveColumn("Size", 0);
        Assert.Equal(["Size", "Modified", "Type"], widths.Order);
        Assert.Equal(DetailsColumnWidths.FirstMovableGridColumn, widths.SizeColumn);
        Assert.Equal(DetailsColumnWidths.FirstMovableGridColumn + 2, widths.TypeColumn);

        widths.MoveColumn("Modified", 5); // past the end: last
        Assert.Equal(["Size", "Type", "Modified"], widths.Order);

        DetailsColumnWidths restored = new();
        restored.Restore(widths.Snapshot());
        Assert.Equal(widths.Order, restored.Order);
    }

    [Theory]
    [InlineData("Size,Type")]
    [InlineData("Size,Size,Type")]
    [InlineData("Name,Type,Size")]
    [InlineData("")]
    public void A_bad_saved_order_falls_back_to_the_default(string order)
    {
        DetailsColumnWidths widths = new();
        widths.Restore(new DetailsColumns { Order = order });
        Assert.Equal(DetailsColumnWidths.Movable, widths.Order);
    }

    [Fact]
    public void Restored_widths_keep_the_minimum()
    {
        DetailsColumnWidths widths = new();
        widths.Restore(new DetailsColumns { Name = 5 });
        Assert.Equal(DetailsColumnWidths.MinWidth, widths.Name);
    }
}
