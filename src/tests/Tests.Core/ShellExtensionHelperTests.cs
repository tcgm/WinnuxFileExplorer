using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace Tests.Core;

/// <summary>
/// Reading the shell menu helper's listing into menu entries.
/// </summary>
public class ShellExtensionHelperTests
{
    // Real output on Windows 10 for a text file (7-Zip, Acrobat, Defender, TortoiseSVN), trimmed.
    private const string Output =
        "0\t1\t0\ts\t7-Zip\n" +
        "1\t1\t0\tc\tAdd to archive...\n" +
        "1\t1\t1\tc\tAdd to \"notes.7z\"\n" +
        "1\t1\t0\ts\tCRC SHA\n" +
        "2\t1\t5\tc\tCRC-32\n" +
        "2\t1\t0\t-\t\n" +
        "2\t1\t16\tc\tSHA-256 -> notes.txt.sha256\n" +
        "0\t2\t0\t-\t\n" +
        "0\t2\t0\tc\tConvert to Ado&be PDF\n" +
        "0\t2\t1\td\tGreyed out\n" +
        "0\t2\t0\t-\t\n" +
        "0\t5\t0\t-\t\n" +
        "0\t5\t0\t-\t\n" +
        "0\t6\t0\tc\tScan with Microsoft Defender...\n" +
        "0\t14\t1\tc\tSVN Chec&kout...\n" +
        "0\t14\t0\ts\t&TortoiseSVN\n" +
        "1\t14\t2\tc\t&Repo-browser\n" +
        "0\t14\t0\t-\t\n";

    [Fact]
    public void The_listing_becomes_entries_grouped_by_extension()
    {
        List<(int, int)> invoked = new();
        IReadOnlyList<ShellMenuItem> items = ShellExtensionHelper.Parse(Output, (h, c) => { invoked.Add((h, c)); return SimpleResult.Ok(); }, ShellMenuOrigin.System);

        Assert.Equal(
            ["7-Zip", "", "Convert to Adobe PDF", "", "Scan with Microsoft Defender...", "", "SVN Checkout...", "TortoiseSVN"],
            items.Select(i => i.Title)
        );
        ShellMenuItem sevenZip = items[0];
        Assert.Equal(["Add to archive...", "Add to \"notes.7z\"", "CRC SHA"], sevenZip.Children!.Select(c => c.Title));
        Assert.Equal(["CRC-32", "", "SHA-256 -> notes.txt.sha256"], sevenZip.Children![2].Children!.Select(c => c.Title));

        sevenZip.Children![2].Children![2].Invoke!();
        items[^1].Children![0].Invoke!();
        Assert.Equal([(1, 16), (14, 2)], invoked);
    }

    [Fact]
    public void Separators_are_tidied()
    {
        IReadOnlyList<ShellMenuItem> items = ShellMenuItem.TidySeparators(
            [ShellMenuItem.Separator, ShellMenuItem.Command("a", null, () => SimpleResult.Ok()), ShellMenuItem.Separator, ShellMenuItem.Separator, ShellMenuItem.Separator]
        );
        Assert.Equal(["a"], items.Select(i => i.Title));
    }

    [Fact]
    public void Windows_command_lines_split_off_the_program()
    {
        Assert.Equal((@"C:\Program Files\x\x.exe", "\"%1\""), ShellVerbs.SplitProgram("\"C:\\Program Files\\x\\x.exe\" \"%1\""));
        Assert.Equal((@"C:\Program Files\x\x.exe", "/a %1"), ShellVerbs.SplitProgram(@"C:\Program Files\x\x.exe /a %1"));
        Assert.Equal(("notepad.exe", "%1"), ShellVerbs.SplitProgram("notepad.exe %1"));
        Assert.Equal(@"x.exe ""C:\a b\c.txt"" C:\a b", ShellVerbs.FillCommandLine("x.exe \"%1\" %W%*", @"C:\a b\c.txt", @"C:\a b", s => s));
    }
}
