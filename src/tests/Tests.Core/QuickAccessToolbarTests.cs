using FileSurfer.Core.Models;

namespace Tests.Core;

public class QuickAccessToolbarTests
{
    [Fact]
    public void Default_is_properties_and_new_folder() =>
        Assert.Equal(
            [QuickAccessCommand.Properties, QuickAccessCommand.NewFolder],
            QuickAccessToolbar.Parse(QuickAccessToolbar.Default)
        );

    [Fact]
    public void Parse_ignores_unknown_and_duplicate_names_and_keeps_toolbar_order() =>
        Assert.Equal(
            [QuickAccessCommand.Undo, QuickAccessCommand.Delete, QuickAccessCommand.Rename],
            QuickAccessToolbar.Parse("Rename, bogus,undo,Delete,Rename,42")
        );

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Empty_settings_mean_no_buttons(string? stored) => Assert.Empty(QuickAccessToolbar.Parse(stored));

    [Fact]
    public void Toggle_adds_and_removes()
    {
        string withUndo = QuickAccessToolbar.Toggle(QuickAccessToolbar.Default, QuickAccessCommand.Undo, true);
        Assert.Equal("Undo,Properties,NewFolder", withUndo);

        string withoutProperties = QuickAccessToolbar.Toggle(withUndo, QuickAccessCommand.Properties, false);
        Assert.Equal("Undo,NewFolder", withoutProperties);

        Assert.Equal(withoutProperties, QuickAccessToolbar.Toggle(withoutProperties, QuickAccessCommand.Undo, true));
    }
}
