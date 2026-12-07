using System.Text.Json;
using FileSurfer.Core;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace Tests.Core;

/// <summary>
/// The right-click entries other programs add, as the Start menu reads them
/// (<c>winnuxexplorer --shell-menu</c>), and finding the one it asks to run.
/// </summary>
public class ShellMenuJsonTests
{
    private static readonly List<string> Ran = [];

    private static ShellMenuItem Command(string title, string? icon = null) =>
        ShellMenuItem.Command(title, icon, () => { Ran.Add(title); return SimpleResult.Ok(); });

    private static IReadOnlyList<ShellMenuItem> Sample() =>
    [
        Command("Open with Code", "vscode"),
        ShellMenuItem.Separator,
        ShellMenuItem.Submenu("7-Zip", "7zip", [Command("Extract Here"), Command("Add to \"a.7z\"")])!,
    ];

    [Fact]
    public void SerializesTitlesIconsSubmenusAndSeparators()
    {
        using JsonDocument doc = JsonDocument.Parse(ShellMenuJson.Serialize(Sample()));
        JsonElement[] items = doc.RootElement.EnumerateArray().ToArray();
        Assert.Equal(3, items.Length);
        Assert.Equal("Open with Code", items[0].GetProperty("title").GetString());
        Assert.Equal("vscode", items[0].GetProperty("icon").GetString());
        Assert.False(items[0].TryGetProperty("children", out _));
        Assert.True(items[1].GetProperty("separator").GetBoolean());
        JsonElement[] sub = items[2].GetProperty("children").EnumerateArray().ToArray();
        Assert.Equal(["Extract Here", "Add to \"a.7z\""], sub.Select(s => s.GetProperty("title").GetString()));
    }

    [Fact]
    public void OneLine()
    {
        Assert.DoesNotContain('\n', ShellMenuJson.Serialize(Sample()));
    }

    [Fact]
    public void FindsACommandByItsTitles()
    {
        Assert.Equal("Extract Here", ShellMenuJson.Find(Sample(), ["7-Zip", "Extract Here"])?.Title);
        Assert.Equal("Open with Code", ShellMenuJson.Find(Sample(), ["Open with Code"])?.Title);
    }

    [Fact]
    public void ASubmenuOrAMissingTitleIsntACommand()
    {
        Assert.Null(ShellMenuJson.Find(Sample(), ["7-Zip"]));
        Assert.Null(ShellMenuJson.Find(Sample(), ["7-Zip", "Nope"]));
        Assert.Null(ShellMenuJson.Find(Sample(), ["Open with Code", "Extract Here"]));
        Assert.Null(ShellMenuJson.Find(Sample(), [""]));
    }

    [Fact]
    public void ReadsTheNameTheStartMenuSends()
    {
        Assert.Equal(["7-Zip", "Extract Here"], ShellMenuJson.ParsePath("[\"7-Zip\",\"Extract Here\"]"));
        Assert.Null(ShellMenuJson.ParsePath("[]"));
        Assert.Null(ShellMenuJson.ParsePath("7-Zip"));
    }

    [Fact]
    public void SheetArgsNeedTheFlagFirstAndAPath()
    {
        Assert.True(SheetArgs.Is(["--properties", "/tmp/a"]));
        Assert.True(SheetArgs.Is(["--open-with", "/tmp/a"]));
        Assert.False(SheetArgs.Is(["--properties"]));
        Assert.False(SheetArgs.Is(["/tmp/a", "--properties"]));
        Assert.False(SheetArgs.Is(null));
    }
}
