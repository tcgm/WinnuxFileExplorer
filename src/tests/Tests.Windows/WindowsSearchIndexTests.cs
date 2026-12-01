using FileSurfer.Windows.Services.Shell;

namespace Tests.Windows;

public class WindowsSearchIndexTests
{
    [Fact]
    public void Query_matches_every_word_literally_under_the_folder()
    {
        Assert.Equal(
            @"SELECT TOP 20000 System.ItemPathDisplay FROM SystemIndex WHERE SCOPE='file:C:\Users\Bob''s' AND System.FileName LIKE '%q3%' AND System.FileName LIKE '%50[%][_]done%'",
            WindowsSearchIndex.Query(["q3", "50%_done"], @"C:\Users\Bob's\", recursive: true)
        );
        Assert.StartsWith(
            @"SELECT TOP 20000 System.ItemPathDisplay FROM SystemIndex WHERE DIRECTORY='file:C:\Docs'",
            WindowsSearchIndex.Query(["a"], @"C:\Docs", recursive: false)
        );
    }

    [Fact]
    public void Indexed_paths_are_given_back_under_the_browsed_folder()
    {
        Assert.Equal(@"C:\Users\Bob\a.txt", WindowsSearchIndex.MapBack(@"Z:\Users\Bob\a.txt", @"Z:\Users\Bob", @"C:\Users\Bob"));
        Assert.Null(WindowsSearchIndex.MapBack(@"Z:\Users\Bobby\a.txt", @"Z:\Users\Bob", @"C:\Users\Bob"));
    }

    [Fact]
    public async Task The_index_answers_or_declines_without_throwing()
    {
        // Read-only query of the machine's index; only whether it answered is checked.
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        IReadOnlyList<string>? paths = await new WindowsSearchIndex().FindAsync(["desktop"], profile, recursive: false, CancellationToken.None);
        if (paths is not null)
            Assert.All(paths, p => Assert.StartsWith(profile, p, StringComparison.OrdinalIgnoreCase));
    }
}
