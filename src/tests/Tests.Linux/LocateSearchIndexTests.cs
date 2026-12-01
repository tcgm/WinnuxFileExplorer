using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

public class LocateSearchIndexTests
{
    [Fact]
    public void Arguments_ask_for_base_names_with_the_longest_word()
    {
        Assert.Equal(["-i", "-b", "-0", "-l", "20000", "--", "report"], LocateSearchIndex.Arguments(["q3", "report"]));
    }

    [Fact]
    public void Results_are_kept_under_the_root_and_must_contain_every_word()
    {
        const string output = "/home/u/Docs/Q3 Report.pdf\0/home/u/Docs/old/q3-report.txt\0/home/u/Docs/report.txt\0/home/other/q3 report\0/home/u/Docsy/q3 report\0";
        Assert.Equal(
            ["/home/u/Docs/Q3 Report.pdf", "/home/u/Docs/old/q3-report.txt"],
            LocateSearchIndex.Filter(output, "/home/u/Docs", recursive: true, ["q3", "report"])
        );
        Assert.Equal(["/home/u/Docs/Q3 Report.pdf"], LocateSearchIndex.Filter(output, "/home/u/Docs/", recursive: false, ["q3", "report"]));
    }

    [Fact]
    public void Pruned_folders_are_not_asked_about()
    {
        string[] pruned = LocateSearchIndex.ParsePrunePaths("# comment\nPRUNE_BIND_MOUNTS=\"yes\"\nPRUNEPATHS=\"/tmp /var/spool /media\"\n");
        Assert.Equal(["/tmp", "/var/spool", "/media"], pruned);
        Assert.True(LocateSearchIndex.IsPruned("/media/usb", pruned));
        Assert.True(LocateSearchIndex.IsPruned("/tmp", pruned));
        Assert.False(LocateSearchIndex.IsPruned("/tmpfiles", pruned));
        Assert.False(LocateSearchIndex.IsPruned("/home/u", pruned));
    }
}
