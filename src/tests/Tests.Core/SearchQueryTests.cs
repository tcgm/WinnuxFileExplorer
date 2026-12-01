using FileSurfer.Core.Models;

namespace Tests.Core;

public class SearchQueryTests
{
    // Wednesday 2026-11-25, 15:00.
    private static readonly DateTime Now = new(2026, 11, 25, 15, 0, 0);

    [Fact]
    public void Parses_words_and_filters()
    {
        SearchQuery q = SearchQuery.Parse("Holiday  photos datemodified:last week kind:Picture size:\"large\" type:jpg");

        Assert.Equal(["holiday", "photos"], q.Words);
        Assert.Equal("last week", q.DateModified);
        Assert.Equal("picture", q.Kind);
        Assert.Equal("large", q.Size);
        Assert.Equal(".jpg", q.Type);
    }

    [Fact]
    public void All_words_must_appear_in_any_order() =>
        Assert.True(SearchQuery.Parse("photos holiday").Matches("Holiday Photos 2025.jpg", false, Now, 10, Now));

    [Fact]
    public void A_missing_word_fails() =>
        Assert.False(SearchQuery.Parse("photos beach").Matches("Holiday Photos.jpg", false, Now, 10, Now));

    [Theory]
    [InlineData("kind:picture", "a.PNG", false, true)]
    [InlineData("kind:picture", "a.txt", false, false)]
    [InlineData("kind:folder", "Docs", true, true)]
    [InlineData("kind:folder", "a.txt", false, false)]
    [InlineData("type:.pdf", "report.pdf", false, true)]
    [InlineData("type:pdf", "report.pdf.txt", false, false)]
    public void Kind_and_type(string query, string name, bool isDir, bool expected) =>
        Assert.Equal(expected, SearchQuery.Parse(query).Matches(name, isDir, Now, 100, Now));

    [Theory]
    [InlineData("empty", 0, true)]
    [InlineData("tiny", 16 * 1024, true)]
    [InlineData("small", 16 * 1024, false)]
    [InlineData("medium", 2L * 1024 * 1024, true)]
    [InlineData("gigantic", 5L * 1024 * 1024 * 1024, true)]
    public void Size_buckets_follow_explorer(string size, long bytes, bool expected) =>
        Assert.Equal(expected, SearchQuery.Parse($"size:{size}").Matches("f.bin", false, Now, bytes, Now));

    [Fact]
    public void Size_filters_skip_folders() =>
        Assert.False(SearchQuery.Parse("size:empty").Matches("Docs", true, Now, null, Now));

    [Theory]
    [InlineData("today", "2026-11-25 08:00", true)]
    [InlineData("today", "2026-11-24 23:59", false)]
    [InlineData("yesterday", "2026-11-24 10:00", true)]
    [InlineData("this month", "2026-11-01 00:00", true)]
    [InlineData("last month", "2026-10-31 12:00", true)]
    [InlineData("last year", "2025-06-01 12:00", true)]
    [InlineData("this year", "2025-12-31 12:00", false)]
    public void Date_ranges(string choice, string modified, bool expected) =>
        Assert.Equal(expected, SearchQuery.Parse($"datemodified:{choice}").Matches("f.txt", false, DateTime.Parse(modified), 1, Now));

    [Fact]
    public void Refine_replaces_the_same_filter_and_keeps_the_rest()
    {
        string q = SearchQuery.WithFilter("report kind:document", "datemodified", "this week");
        Assert.Equal("report kind:document datemodified:\"this week\"", q);

        q = SearchQuery.WithFilter(q, "kind", "picture");
        Assert.Equal("report datemodified:\"this week\" kind:picture", q);
        Assert.Equal("this week", SearchQuery.Parse(q).DateModified);
    }

    [Fact]
    public void Content_filter_is_parsed_and_leaves_the_name_words()
    {
        SearchQuery q = SearchQuery.Parse("report content:\"Quarterly Totals\"");
        Assert.Equal(["report"], q.Words);
        Assert.Equal("quarterly totals", q.Content);
        Assert.False(q.IsEmpty);
        Assert.True(SearchQuery.Parse("content:budget").Words.Count == 0);
    }

    [Fact]
    public void File_contents_are_matched_case_insensitively_and_binaries_skipped()
    {
        string dir = Directory.CreateTempSubdirectory("winnux-content-").FullName;
        try
        {
            string text = Path.Combine(dir, "notes.txt");
            File.WriteAllText(text, "Meeting about the Quarterly Totals and the budget.");
            string binary = Path.Combine(dir, "data.bin");
            File.WriteAllBytes(binary, [.. "budget"u8, 0, 1, 2]);

            Assert.True(SearchQuery.FileContains(text, ["quarterly totals"]));
            Assert.True(SearchQuery.FileContains(text, ["budget", "meeting"])); // every word
            Assert.False(SearchQuery.FileContains(text, ["budget", "missing"]));
            Assert.False(SearchQuery.FileContains(binary, ["budget"]));
            Assert.False(SearchQuery.FileContains(Path.Combine(dir, "gone.txt"), ["x"]));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
