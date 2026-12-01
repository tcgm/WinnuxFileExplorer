using FileSurfer.Core;
using FileSurfer.Core.Models;

namespace Tests.Core;

public class FolderViewStoreTests
{
    private static readonly FolderView Icons = new(DisplayMode.LargeIconView, SortBy.Date, true, GroupBy.None);
    private static readonly FolderView Details = new(DisplayMode.ListView, SortBy.Name, false, GroupBy.Type);

    [Fact]
    public void Columns_round_trip_and_old_views_have_none()
    {
        FolderViewStore store = new();
        DetailsColumns columns = new() { Name = 333, ShowCreated = true, Order = "Size,Type,Modified,Created" };
        store.Set("local:/photos", Icons with { Columns = columns });

        FolderViewStore loaded = FolderViewStore.FromJson(store.ToJson());
        Assert.Equal(columns, loaded.Get("local:/photos")?.Columns);

        FolderViewStore old = FolderViewStore.FromJson(
            """{"folders":{"local:/a":{"View":"ListView","Sort":"Name","SortReversed":false,"Group":"None"}}}"""
        );
        Assert.Null(old.Get("local:/a")?.Columns);
        Assert.Equal(DisplayMode.ListView, old.Get("local:/a")?.View);
    }

    [Fact]
    public void RemembersPerFolder()
    {
        FolderViewStore store = new();
        store.Set("local:/photos", Icons);
        store.Set("local:/docs", Details);

        Assert.Equal(Icons, store.Get("local:/photos"));
        Assert.Equal(Details, store.Get("local:/docs"));
        Assert.Null(store.Get("local:/other"));
    }

    [Fact]
    public void ApplyToAllFolders_SetsDefaultsAndForgetsFolders()
    {
        FolderViewStore store = new();
        store.Set("local:/photos", Icons);

        store.ApplyToAllFolders(Details);

        Assert.Equal(Details, store.Defaults);
        Assert.Null(store.Get("local:/photos"));
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void ForgetsLeastRecentlyUsedBeyondCap()
    {
        FolderViewStore store = new();
        store.Set("keep", Icons);
        for (int i = 0; i < FolderViewStore.MaxFolders; i++)
        {
            store.Set($"f{i}", Details);
            if (i % 100 == 0)
                store.Get("keep"); // keep it recently used
        }

        Assert.Equal(FolderViewStore.MaxFolders, store.Count);
        Assert.Equal(Icons, store.Get("keep"));
        Assert.Null(store.Get("f0"));
    }

    [Fact]
    public void JsonRoundTrip()
    {
        FolderViewStore store = new() { Defaults = Details };
        store.Set("local:/photos", Icons);

        FolderViewStore back = FolderViewStore.FromJson(store.ToJson());

        Assert.Equal(Details, back.Defaults);
        Assert.Equal(Icons, back.Get("local:/photos"));
        Assert.Equal(0, FolderViewStore.FromJson("not json").Count);
    }
}
