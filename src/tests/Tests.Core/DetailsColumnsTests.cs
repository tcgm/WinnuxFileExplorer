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
        Assert.Equal(["Size", "Modified", "Type", "Created", "Dimensions", "Length"], widths.Order);
        Assert.Equal(DetailsColumnWidths.FirstMovableGridColumn, widths.SizeColumn);
        Assert.Equal(DetailsColumnWidths.FirstMovableGridColumn + 2, widths.TypeColumn);

        widths.MoveColumn("Modified", 9); // past the end: last
        Assert.Equal(["Size", "Type", "Created", "Dimensions", "Length", "Modified"], widths.Order);

        DetailsColumnWidths restored = new();
        restored.Restore(widths.Snapshot());
        Assert.Equal(widths.Order, restored.Order);
    }

    [Theory]
    [InlineData("Size,Size,Type", "Size,Type,Modified,Created,Dimensions,Length")]
    [InlineData("Name,Type,Size", "Type,Size,Modified,Created,Dimensions,Length")]
    [InlineData("", "Modified,Type,Size,Created,Dimensions,Length")]
    // Saved before Date created existed: the user's order is kept, the new column follows.
    [InlineData("Size,Modified,Type", "Size,Modified,Type,Created,Dimensions,Length")]
    public void Saved_orders_keep_known_columns_and_add_missing_ones(string saved, string expected)
    {
        DetailsColumnWidths widths = new();
        widths.Restore(new DetailsColumns { Order = saved });
        Assert.Equal(expected.Split(','), widths.Order);
    }

    [Fact]
    public void Date_created_is_off_by_default_and_round_trips()
    {
        DetailsColumnWidths widths = new();
        Assert.False(widths.ShowCreated);
        widths.ShowCreated = true;
        widths.Created = 200;

        DetailsColumnWidths restored = new();
        restored.Restore(widths.Snapshot());
        Assert.True(restored.ShowCreated);
        Assert.Equal(200, restored.Created);
    }

    [Fact]
    public void Restored_widths_keep_the_minimum()
    {
        DetailsColumnWidths widths = new();
        widths.Restore(new DetailsColumns { Name = 5 });
        Assert.Equal(DetailsColumnWidths.MinWidth, widths.Name);
    }
}
