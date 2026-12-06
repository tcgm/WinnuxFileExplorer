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

/// <summary>
/// Verbs that are COM objects: Explorer commands (ExplorerCommandHandler, as Notepad++ registers
/// "Edit with Notepad++") and DelegateExecute verbs.
/// </summary>
public class ShellVerbObjectTests
{
    private sealed class FakeRegistry(Dictionary<string, Dictionary<string, string>> keys) : IClassesRegistry
    {
        public string? Value(string key, string name = "") =>
            keys.TryGetValue(key, out Dictionary<string, string>? values) && values.TryGetValue(name, out string? value) ? value : null;

        public IReadOnlyList<string> Subkeys(string key) =>
            keys.Keys.Where(k => k.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase) && !k[(key.Length + 1)..].Contains('\\'))
                .Select(k => k[(key.Length + 1)..])
                .ToList();
    }

    private static FakeRegistry Registry() => new(new(StringComparer.OrdinalIgnoreCase)
    {
        [@"*\shell\ANotepad++64"] = new() { [""] = "Notepad++ Context menu", ["ExplorerCommandHandler"] = "{B298D29A-A6ED-11DE-BA8C-A68E55D89593}" },
        [@"*\shell\hidden"] = new() { ["ExplorerCommandHandler"] = "{00000000-0000-0000-0000-000000000001}", ["Extended"] = "" },
        [@"*\shell\setwallpaper"] = new() { [""] = "Set as desktop background" },
        [@"*\shell\setwallpaper\command"] = new() { ["DelegateExecute"] = "{FF609CC7-D34D-4049-A1AA-2293517FFCC6}" },
    });

    private static readonly ShellMenuRequest Request = new(@"C:\x", [@"C:\x\a.jpg"], false);
    private static readonly IReadOnlyList<VerbTarget> Targets = [new(@"C:\x\a.jpg", false)];

    [Fact]
    public void Explorer_commands_are_found_and_left_to_the_helper()
    {
        Assert.Equal(["{B298D29A-A6ED-11DE-BA8C-A68E55D89593}"], ShellVerbs.ExplorerCommands(Registry(), Request, Targets));
        Assert.Equal(2, ShellVerbs.ExplorerCommands(Registry(), Request with { Extended = true }, Targets).Count);
        Assert.DoesNotContain("Notepad++ Context menu", ShellVerbs.Items(Registry(), Request, Targets, (_, _) => SimpleResult.Ok(), ShellMenuOrigin.System, null).Select(i => i.Title));
    }

    [Fact]
    public void Delegate_execute_verbs_run_their_object_where_possible()
    {
        List<(string, string)> ran = new();
        IReadOnlyList<ShellMenuItem> items = ShellVerbs.Items(Registry(), Request, Targets, (_, _) => SimpleResult.Ok(), ShellMenuOrigin.System, null, (clsid, verb) => { ran.Add((clsid, verb)); return SimpleResult.Ok(); });

        ShellMenuItem wallpaper = Assert.Single(items);
        wallpaper.Invoke!();
        Assert.Equal([("{FF609CC7-D34D-4049-A1AA-2293517FFCC6}", "setwallpaper")], ran);
        Assert.Empty(ShellVerbs.Items(Registry(), Request, Targets, (_, _) => SimpleResult.Ok(), ShellMenuOrigin.System, null));
    }

    [Fact]
    public void Explorer_commands_are_listed_together_like_verbs()
    {
        IReadOnlyList<ShellMenuItem> items = ShellExtensionHelper.Parse(
            "0\t1000\t0\tc\tEdit with Notepad++\n0\t1001\t0\tc\tEdit with Photos\n0\t3\t0\tc\tWhat's locking this file?\n",
            (_, _) => SimpleResult.Ok(),
            ShellMenuOrigin.System
        );
        Assert.Equal(["Edit with Notepad++", "Edit with Photos", "", "What's locking this file?"], items.Select(i => i.Title));
    }

    [Fact]
    public void Entries_with_the_same_title_show_once()
    {
        ShellMenuItem verb = ShellMenuItem.Command("Open with Code", null, () => SimpleResult.Ok());
        ShellMenuItem command = ShellMenuItem.Command("Open with &Code", null, () => SimpleResult.Ok());
        Assert.Single(CompositeShellMenuProvider.MergeGroups([[verb], [command]]));
    }
}
