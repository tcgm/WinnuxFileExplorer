using FileSurfer.Core.Models;

namespace Tests.Core;

public class FrequentFolderHistoryTests
{
    private static readonly DateTime Now = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

    private static IReadOnlyList<string> Top(FrequentFolderHistory h, int count = 8, params string[] pinned) =>
        h.Top(count, Now, pinned.Contains, _ => true);

    [Fact]
    public void MoreVisitsRankHigher()
    {
        FrequentFolderHistory h = new();
        h.Record("/a", Now);
        for (int i = 0; i < 3; i++)
            h.Record("/b", Now);

        Assert.Equal(["/b", "/a"], Top(h));
    }

    [Fact]
    public void OldVisitsDecay()
    {
        FrequentFolderHistory h = new();
        for (int i = 0; i < 10; i++)
            h.Record("/old-project", Now.AddDays(-120)); // ~17 weeks ago
        for (int i = 0; i < 2; i++)
            h.Record("/this-week", Now.AddDays(-1));

        Assert.Equal("/this-week", Top(h)[0]);
    }

    [Fact]
    public void PinnedAndMissingFoldersAreSkipped()
    {
        FrequentFolderHistory h = new();
        h.Record("/pinned", Now);
        h.Record("/gone", Now);
        h.Record("/kept", Now);

        IReadOnlyList<string> top = h.Top(8, Now, p => p == "/pinned", p => p != "/gone");

        Assert.Equal(["/kept"], top);
    }

    [Fact]
    public void RemoveAndClearForget()
    {
        FrequentFolderHistory h = new();
        h.Record("/a", Now);
        h.Record("/b", Now);

        Assert.True(h.Remove("/a"));
        Assert.Equal(["/b"], Top(h));
        h.Clear();
        Assert.Empty(Top(h));
    }

    [Fact]
    public void HistoryIsCapped()
    {
        FrequentFolderHistory h = new();
        for (int i = 0; i < FrequentFolderHistory.MaxEntries + 50; i++)
            h.Record($"/f{i}", Now.AddMinutes(i));

        Assert.Equal(FrequentFolderHistory.MaxEntries, h.Count);
    }

    [Fact]
    public void JsonRoundTrip_AndGarbageIsEmpty()
    {
        FrequentFolderHistory h = new();
        h.Record("/a", Now);
        h.Record("/a", Now);
        h.Record("/b", Now);

        FrequentFolderHistory back = FrequentFolderHistory.FromJson(h.ToJson());

        Assert.Equal(Top(h), Top(back));
        Assert.Equal(0, FrequentFolderHistory.FromJson("{ not json").Count);
    }
}
