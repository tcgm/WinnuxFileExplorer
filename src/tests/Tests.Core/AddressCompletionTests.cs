using FileSurfer.Core.Models;

namespace Tests.Core;

public class AddressCompletionTests
{
    private static readonly char[] Slash = ['/'];

    private static IEnumerable<string> Dirs(string parent) =>
        parent switch
        {
            "/home/ana/" => ["Documents", "Downloads", "Music", ".config", "desktop-files"],
            "/" => ["home", "etc"],
            _ => [],
        };

    [Fact]
    public void Completes_subfolders_of_the_folder_typed_so_far()
    {
        Assert.Equal(["/home/ana/desktop-files", "/home/ana/Documents", "/home/ana/Downloads"],
            AddressCompletion.Suggest("/home/ana/d", [], Dirs, Slash));
        Assert.Equal(["/home/ana/desktop-files", "/home/ana/Documents", "/home/ana/Downloads", "/home/ana/Music"],
            AddressCompletion.Suggest("/home/ana/", [], Dirs, Slash));
    }

    [Fact]
    public void Dot_folders_only_when_a_dot_is_typed()
    {
        Assert.DoesNotContain("/home/ana/.config", AddressCompletion.Suggest("/home/ana/", [], Dirs, Slash));
        Assert.Equal(["/home/ana/.config"], AddressCompletion.Suggest("/home/ana/.", [], Dirs, Slash));
    }

    [Fact]
    public void Recent_locations_follow_and_fill_an_empty_box()
    {
        string[] recent = ["/srv/data", "/home/ana/Music/Live", "/home/ana/Documents"];
        Assert.Equal(["/home/ana/Music", "/home/ana/Music/Live"], AddressCompletion.Suggest("/home/ana/M", recent, Dirs, Slash));
        Assert.Equal(recent, AddressCompletion.Suggest("", recent, Dirs, Slash));
        Assert.Equal(["/srv/data"], AddressCompletion.Suggest("/srv/d", recent, Dirs, Slash));
    }

    [Fact]
    public void The_typed_text_itself_is_not_suggested() =>
        Assert.Empty(AddressCompletion.Suggest("/srv/data", ["/srv/data"], Dirs, Slash));
}
