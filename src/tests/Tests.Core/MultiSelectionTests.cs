using FileSurfer.Core.Models;

namespace Tests.Core;

public class MultiSelectionTests
{
    private static readonly string Docs = Path.Combine(Path.GetTempPath(), "Docs");

    [Fact]
    public void Counts_files_and_folders()
    {
        MultiSelection m = MultiSelection.Describe(
            [(Path.Combine(Docs, "a.txt"), false, "Text Document"), (Path.Combine(Docs, "b.txt"), false, "Text Document"), (Path.Combine(Docs, "Old"), true, "File folder")]
        );
        Assert.Equal("2 files, 1 folder", m.Header);
        Assert.Equal("Multiple types", m.Type);
        Assert.Equal($"All in {Docs}", m.Location);
        Assert.Equal("a.txt, b.txt, Old", m.Title);
    }

    [Fact]
    public void Same_type_and_various_locations()
    {
        MultiSelection m = MultiSelection.Describe(
            [(Path.Combine(Docs, "a.txt"), false, "Text Document"), (Path.Combine(Docs, "x", "b.txt"), false, "Text Document")]
        );
        Assert.Equal("2 files", m.Header);
        Assert.Equal("All of type Text Document", m.Type);
        Assert.Equal("Various locations", m.Location);
    }

    [Fact]
    public void Long_selections_shorten_the_title()
    {
        var items = Enumerable.Range(1, 5).Select(i => (Path.Combine(Docs, $"f{i}"), true, "File folder")).ToArray();
        Assert.Equal("f1, f2, f3, ... ", MultiSelection.Describe(items).Title + " ");
        Assert.Equal("5 folders", MultiSelection.Describe(items).Header);
    }
}
