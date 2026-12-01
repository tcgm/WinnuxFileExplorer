using FileSurfer.Core.Models;

namespace Tests.Core;

public class RecentSearchesTests
{
    [Fact]
    public void Newest_first_without_duplicates()
    {
        List<string> list = RecentSearches.Add([], "report", refining: false);
        list = RecentSearches.Add(list, "budget", refining: false);
        list = RecentSearches.Add(list, "REPORT", refining: false);
        Assert.Equal(["REPORT", "budget"], list);
    }

    [Fact]
    public void Typing_on_refines_the_newest_entry()
    {
        List<string> list = RecentSearches.Add(["older"], "rep", refining: false);
        list = RecentSearches.Add(list, "report", refining: true);
        list = RecentSearches.Add(list, "report 2026", refining: true);
        Assert.Equal(["report 2026", "older"], list);

        // A different search in the same session is a new entry.
        list = RecentSearches.Add(list, "budget", refining: true);
        Assert.Equal(["budget", "report 2026", "older"], list);
    }

    [Fact]
    public void Keeps_at_most_ten_and_ignores_blank_queries()
    {
        List<string> list = [];
        for (int i = 0; i < 15; i++)
            list = RecentSearches.Add(list, $"q{i}", refining: false);
        Assert.Equal(RecentSearches.Max, list.Count);
        Assert.Equal("q14", list[0]);
        Assert.Equal(list, RecentSearches.Add(list, "   ", refining: false));
    }
}
