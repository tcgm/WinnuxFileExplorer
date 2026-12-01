using FileSurfer.Core.ViewModels;

namespace Tests.Core;

public class ChooseDetailsModelTests
{
    [Fact]
    public void Rows_start_with_name_then_the_current_order()
    {
        DetailsColumnWidths columns = new();
        columns.MoveColumn("Size", 0);
        ChooseDetailsModel model = new(columns);
        Assert.Equal(["Name", "Size", "Modified", "Type", "Created", "Dimensions", "Length"], model.Rows.Select(r => r.Key));
        Assert.True(model.Rows[0].IsFixed);
        Assert.False(model.Rows.Single(r => r.Key == "Created").Visible);
    }

    [Fact]
    public void Name_stays_first_and_visible()
    {
        ChooseDetailsModel model = new(new DetailsColumnWidths());
        Assert.Equal(0, model.Move(0, +1)); // Name can't move
        Assert.Equal(1, model.Move(1, -1)); // nothing moves above Name
        model.Rows[0].Visible = false;
        Assert.True(model.Rows[0].Visible);
    }

    [Fact]
    public void Ok_applies_order_visibility_and_widths()
    {
        DetailsColumnWidths columns = new();
        ChooseDetailsModel model = new(columns);
        int created = model.Rows.FindIndex(r => r.Key == "Created");
        while (created > 1)
            created = model.Move(created, -1);
        model.Rows[1].Visible = true;
        model.Rows[1].Width = 210;
        model.Rows.Single(r => r.Key == "Type").Visible = false;
        model.Rows[0].Width = 20; // below the minimum

        model.ApplyTo(columns);

        Assert.Equal(["Created", "Modified", "Type", "Size", "Dimensions", "Length"], columns.Order);
        Assert.True(columns.ShowCreated);
        Assert.Equal(210, columns.Created);
        Assert.False(columns.ShowType);
        Assert.Equal(DetailsColumnWidths.MinWidth, columns.Name);
    }
}
