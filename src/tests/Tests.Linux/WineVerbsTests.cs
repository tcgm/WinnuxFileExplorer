using FileSurfer.Core.Services.Shell;
using FileSurfer.Linux.Services.Shell.ShellMenus;

namespace Tests.Linux;

/// <summary>
/// Right-click entries of Windows programs in Wine: the prefix's registry, Explorer's lookup of
/// verbs, and the command lines run.
/// </summary>
public sealed class WineVerbsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("winnux-wine-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    // As Wine writes user.reg (HKCU): escaped backslashes, timestamps, str(2) for expandable strings.
    private const string UserReg = """
        WINE REGISTRY Version 2
        ;; All keys relative to \\User\\S-1-5-21-0-0-0-1000

        #arch=win64

        [Software\\Classes\\*\\shell\\VSCode] 1700000000
        #time=1da0000000000000
        @="Open w&ith Code"
        "Icon"="C:\\Program Files\\Microsoft VS Code\\Code.exe"

        [Software\\Classes\\*\\shell\\VSCode\\command] 1700000000
        @="\"C:\\Program Files\\Microsoft VS Code\\Code.exe\" \"%1\""

        [Software\\Classes\\Directory\\Background\\shell\\VSCode] 1700000000
        @="Open w&ith Code"

        [Software\\Classes\\Directory\\Background\\shell\\VSCode\\command] 1700000000
        @="\"C:\\Program Files\\Microsoft VS Code\\Code.exe\" \"%V\""

        [Software\\Classes\\*\\shell\\secret] 1700000000
        @="Hidden unless Shift"
        "Extended"=""

        [Software\\Classes\\*\\shell\\secret\\command] 1700000000
        @="notepad.exe \"%1\""

        [Software\\Classes\\*\\shell\\gone] 1700000000
        "LegacyDisable"=""

        [Software\\Classes\\*\\shell\\gone\\command] 1700000000
        @="notepad.exe"

        [Software\\Environment] 1700000000
        "TEMP"="x"
        """;

    private const string SystemReg = """
        WINE REGISTRY Version 2

        [Software\\Classes\\.7z] 1700000000
        @="7-Zip.7z"

        [Software\\Classes\\7-Zip.7z\\shell\\open\\command] 1700000000
        @="\"C:\\Program Files\\7-Zip\\7zFM.exe\" \"%1\""

        [Software\\Classes\\7-Zip.7z\\shell\\tools] 1700000000
        "MUIVerb"="Archive tools"
        "SubCommands"=""

        [Software\\Classes\\7-Zip.7z\\shell\\tools\\shell\\test\\command] 1700000000
        @="%ProgramFiles%\\7-Zip\\7z.exe t \"%1\""

        [Software\\Classes\\*\\shell\\VSCode\\command] 1700000000
        @="\"C:\\old\\Code.exe\" \"%1\""
        """;

    private static WineRegistry Registry()
    {
        WineRegistry registry = new();
        registry.Add(new StringReader(SystemReg));
        registry.Add(new StringReader(UserReg));
        return registry;
    }

    private static readonly MimeResolver Mimes = new(new Dictionary<string, string>(), _ => null, new Dictionary<string, IReadOnlyList<string>>(), new Dictionary<string, string>());

    private ActionContext Context(bool extended, params string[] names)
    {
        string[] paths = names.Select(n =>
        {
            string path = Path.Combine(_dir, n);
            if (n.EndsWith('/'))
                Directory.CreateDirectory(path);
            else
                File.WriteAllText(path, "x");
            return path.TrimEnd('/');
        }).ToArray();
        return new ActionContext(new ShellMenuRequest(_dir, paths, extended), Mimes);
    }

    private static WinePrefix Prefix() => new("Wine", "/home/u/.wine", ["wine"]);

    [Fact]
    public void Registry_files_are_read_with_user_values_over_system_ones()
    {
        WineRegistry registry = Registry();

        Assert.Equal("Open w&ith Code", registry.Value(@"*\shell\VSCode"));
        Assert.Equal("\"C:\\Program Files\\Microsoft VS Code\\Code.exe\" \"%1\"", registry.Value(@"*\shell\VSCode\command"));
        Assert.Equal("7-Zip.7z", registry.Value(".7z"));
        Assert.Contains("VSCode", registry.Subkeys(@"*\shell"));
        Assert.False(registry.HasKey("Environment")); // only Software\Classes is kept
    }

    [Fact]
    public void A_file_gets_its_progid_and_all_files_verbs_without_standard_or_disabled_ones()
    {
        IReadOnlyList<ShellMenuItem> items = WineVerbs.Items(Prefix(), Registry(), Context(false, "a.7z"));

        Assert.Equal(["Archive tools", "Open with Code"], items.Select(i => i.Title));
        Assert.All(items, i => Assert.Equal(ShellMenuOrigin.Wine, i.Origin));
        Assert.Equal(["test"], items[0].Children!.Select(c => c.Title));
    }

    [Fact]
    public void Extended_verbs_need_shift_and_the_background_has_its_own()
    {
        Assert.Contains("Hidden unless Shift", WineVerbs.Items(Prefix(), Registry(), Context(true, "b.txt")).Select(i => i.Title));
        Assert.DoesNotContain("Hidden unless Shift", WineVerbs.Items(Prefix(), Registry(), Context(false, "c.txt")).Select(i => i.Title));

        ActionContext background = new(new ShellMenuRequest(_dir, [], false), Mimes);
        Assert.Equal(["Open with Code"], WineVerbs.Items(Prefix(), Registry(), background).Select(i => i.Title));
        Assert.Empty(WineVerbs.Items(Prefix(), Registry(), Context(false, "folder/")));
    }

    [Fact]
    public void Command_lines_get_the_windows_path_and_prefix_folders()
    {
        Assert.Equal(
            [@"C:\Program Files\Microsoft VS Code\Code.exe", @"Z:\home\u\a b.txt"],
            WineVerbs.CommandLine(Prefix(), "\"C:\\Program Files\\Microsoft VS Code\\Code.exe\" \"%1\"", @"Z:\home\u\a b.txt", @"Z:\home\u")
        );
        Assert.Equal(
            [@"C:\Program Files\7-Zip\7z.exe", "t", @"Z:\x.7z"],
            WineVerbs.CommandLine(Prefix(), "%ProgramFiles%\\7-Zip\\7z.exe t \"%1\"", @"Z:\x.7z", @"Z:\")
        );
        Assert.Equal(
            [@"C:\Program Files\App\app.exe", "/open", @"Z:\x.txt"],
            WineVerbs.CommandLine(Prefix(), "C:\\Program Files\\App\\app.exe /open %1", @"Z:\x.txt", @"Z:\")
        );
    }

    [Fact]
    public void Windows_command_lines_split_like_the_c_runtime()
    {
        Assert.Equal(["a", "b c", "d\"e", @"f\"], ShellVerbs.SplitWindowsCommandLine("a \"b c\" d\\\"e \"f\\\\\""));
    }

    [Fact]
    public void Unix_paths_map_to_the_prefixs_drive_letters()
    {
        (char, string)[] drives = [('c', "/home/u/.wine/drive_c"), ('z', "/")];

        Assert.Equal(@"C:\users\u\notes.txt", WinePrefix.ToWindowsPath("/home/u/.wine/drive_c/users/u/notes.txt", drives));
        Assert.Equal(@"Z:\home\u\Documents\a.txt", WinePrefix.ToWindowsPath("/home/u/Documents/a.txt", drives));
    }

    [Fact]
    public void Prefixes_are_found_with_their_runners()
    {
        string home = Directory.CreateDirectory(Path.Combine(_dir, "home")).FullName;
        string wine = Directory.CreateDirectory(Path.Combine(home, ".wine")).FullName;
        File.WriteAllText(Path.Combine(wine, "system.reg"), "WINE REGISTRY Version 2\n");
        string bottle = Directory.CreateDirectory(Path.Combine(home, ".local/share/bottles/bottles/Office")).FullName;
        File.WriteAllText(Path.Combine(bottle, "system.reg"), "WINE REGISTRY Version 2\n");
        File.WriteAllText(Path.Combine(bottle, "bottle.yml"), "Name: Office\nRunner: soda-9.0-1\n");
        string runner = Directory.CreateDirectory(Path.Combine(home, ".local/share/bottles/runners/soda-9.0-1/bin")).FullName;
        File.WriteAllText(Path.Combine(runner, "wine"), "");

        IReadOnlyList<WinePrefix> prefixes = WinePrefixes.Find(home, _ => null, p => p == "wine");

        Assert.Equal(["Wine", "Bottles: Office"], prefixes.Select(p => p.Name));
        Assert.Equal([Path.Combine(runner, "wine")], prefixes[1].Launcher);
        Assert.Equal(bottle, prefixes[1].Environment["WINEPREFIX"]);
    }
}
