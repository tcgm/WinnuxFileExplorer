using System.Xml.Linq;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Linux.Services.Shell;
using FileSurfer.Linux.Services.Shell.ShellMenus;

namespace Tests.Linux;

/// <summary>
/// Right-click entries from other programs: the file manager action formats, the built-in
/// stand-ins for Windows-only entries, and how duplicates are settled.
/// </summary>
public sealed class ShellMenuTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("winnux-menu-").FullName;

    private static readonly MimeResolver Mimes = new(
        new Dictionary<string, string>
        {
            ["txt"] = "text-plain",
            ["cs"] = "text-x-csharp",
            ["png"] = "image-png",
            ["7z"] = "application-x-7z-compressed",
            ["mp3"] = "audio-mpeg",
            ["py"] = "text-x-python",
        },
        _ => null,
        new Dictionary<string, IReadOnlyList<string>> { ["text/x-csharp"] = ["text/plain"] },
        new Dictionary<string, string>()
    );

    public void Dispose() => Directory.Delete(_dir, true);

    private string File(string name)
    {
        string path = Path.Combine(_dir, name);
        System.IO.File.WriteAllText(path, "x");
        return path;
    }

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_dir, name)).FullName;

    private ActionContext Context(params string[] paths) => new(new ShellMenuRequest(_dir, paths, false), Mimes);

    private ActionContext Background() => new(new ShellMenuRequest(_dir, [], false), Mimes);

    // ---- File types

    [Fact]
    public void Types_match_their_parents_wildcards_and_kde_patterns()
    {
        Assert.True(Mimes.Matches("text/x-csharp", "text/plain"));
        Assert.True(Mimes.Matches("image/png", "image/*"));
        Assert.True(Mimes.Matches("inode/directory", "all/all"));
        Assert.False(Mimes.Matches("inode/directory", "all/allfiles"));
        Assert.True(Mimes.Matches("image/png", "application/octet-stream"));
        Assert.False(Mimes.Matches("image/png", "text/plain"));
    }

    // ---- KDE service menus

    private static KeyFile Kde(string mime, string extra = "") =>
        KeyFile.Parse($"""
            [Desktop Entry]
            Type=Service
            MimeType={mime}
            Actions=one;two;
            {extra}

            [Desktop Action one]
            Name=Do one
            Name[de]=Eins machen
            Icon=edit
            Exec=sh -c true %F

            [Desktop Action two]
            Name=Do two
            Exec=sh -c true %f
            """);

    [Fact]
    public void Kde_service_menus_match_by_type_and_translate()
    {
        KdeServiceMenus kde = new([], ["de"]);
        ActionContext csharp = Context(File("a.cs"));

        Assert.Equal(["Eins machen", "Do two"], kde.FromFile(Kde("text/plain;"), "x.desktop", csharp).Select(i => i.Title));
        Assert.Empty(kde.FromFile(Kde("image/*;"), "x.desktop", csharp));
    }

    [Fact]
    public void Kde_submenus_and_url_counts_are_honoured()
    {
        KdeServiceMenus kde = new([], []);
        ActionContext two = Context(File("a.txt"), File("b.txt"));

        ShellMenuItem sub = Assert.Single(kde.FromFile(Kde("text/plain", "X-KDE-Submenu=Tools"), "x.desktop", two));
        Assert.Equal("Tools", sub.Title);
        Assert.Equal(2, sub.Children!.Count);
        Assert.Empty(kde.FromFile(Kde("text/plain", "X-KDE-MaxNumberOfUrls=1"), "x.desktop", two));
    }

    [Fact]
    public void Kde_folder_menus_show_on_the_background_for_the_open_folder()
    {
        KdeServiceMenus kde = new([], []);

        Assert.Equal(2, kde.FromFile(Kde("inode/directory"), "x.desktop", Background()).Count());
        Assert.Empty(kde.FromFile(Kde("all/allfiles"), "x.desktop", Background()));
    }

    // ---- Nemo actions

    private static KeyFile Nemo(string selection, string extensions) =>
        KeyFile.Parse($"""
            [Nemo Action]
            Name=Shrink %N
            Exec=<shrink.sh %F>
            Selection={selection}
            Extensions={extensions}
            """);

    [Fact]
    public void Nemo_actions_follow_selection_and_extensions()
    {
        NemoActions nemo = new([], []);
        string png = File("pic.png");

        Assert.Equal("Shrink pic.png", nemo.FromFile(Nemo("s", "png;jpg;"), "/a/x.nemo_action", Context(png))?.Title);
        Assert.Null(nemo.FromFile(Nemo("s", "txt;"), "/a/x.nemo_action", Context(png)));
        Assert.Null(nemo.FromFile(Nemo("m", "any;"), "/a/x.nemo_action", Context(png)));
        Assert.NotNull(nemo.FromFile(Nemo("none", "any;"), "/a/x.nemo_action", Background()));
        Assert.Null(nemo.FromFile(Nemo("s", "dir;"), "/a/x.nemo_action", Context(png)));
    }

    [Fact]
    public void Nemo_exec_runs_the_script_next_to_the_action()
    {
        ActionContext context = Context(File("a.png"), File("b b.png"));
        IReadOnlyList<string> argv = NemoActions.Argv("<shrink.sh %F> --into %P", "/actions", context.Targets, "/pics");

        Assert.Equal(["/actions/shrink.sh", context.Targets[0].Path, context.Targets[1].Path, "--into", "/pics"], argv);
    }

    // ---- FileManager-Actions

    private static KeyFile Fma(string extra = "", string profile = "") =>
        KeyFile.Parse($"""
            [Desktop Entry]
            Type=Action
            Name=Hash it
            Profiles=main;
            {extra}

            [X-Action-Profile main]
            Exec=sh -c true %f
            MimeTypes=text/*;
            {profile}
            """);

    [Fact]
    public void File_manager_actions_check_their_profile()
    {
        FileManagerActions fma = new([], []);
        ActionContext text = Context(File("a.txt"));

        Assert.Equal("Hash it", fma.FromFile(Fma(), text)?.Title);
        Assert.Null(fma.FromFile(Fma(), Context(File("a.png"))));
        Assert.Null(fma.FromFile(Fma(profile: "SelectionCount=>1"), text));
        Assert.Null(fma.FromFile(Fma(), Background())); // TargetLocation is off by default
        Assert.Null(fma.FromFile(Fma(extra: "Enabled=false"), text));
    }

    [Fact]
    public void File_manager_action_codes_expand()
    {
        ActionContext context = Context(File("a.txt"), File("b.txt"));

        Assert.Equal(
            ["tool", "--count=2", context.Targets[0].Path, context.Targets[1].Path, "a"],
            FileManagerActions.Argv("tool --count=%c %F %w", context.Targets)
        );
        Assert.True(FileManagerActions.CountMatches(">0", 1));
        Assert.False(FileManagerActions.CountMatches("=1", 2));
    }

    // ---- Thunar and scripts

    [Fact]
    public void Thunar_actions_match_kinds_patterns_and_ranges()
    {
        XDocument uca = XDocument.Parse("""
            <actions>
              <action><name>Edit text</name><command>gedit %F</command><patterns>*.txt</patterns><text-files/></action>
              <action><name>Folder thing</name><command>ls %f</command><patterns>*</patterns><directories/><submenu>Tools</submenu></action>
              <action><name>Two only</name><command>diff %F</command><patterns>*</patterns><range>2</range><text-files/></action>
            </actions>
            """);

        Assert.Equal(["Edit text"], ThunarActions.FromXml(uca, Context(File("a.txt"))).Select(i => i.Title));
        ShellMenuItem tools = Assert.Single(ThunarActions.FromXml(uca, Context(Folder("sub"))));
        Assert.Equal("Tools", tools.Title);
        Assert.Equal(["Folder thing"], tools.Children!.Select(c => c.Title));
    }

    [Fact]
    public void Thunar_commands_get_quoted_values()
    {
        ActionContext context = Context(File("it's.txt"));
        Assert.Equal($"cat '{_dir}/it'\\''s.txt' 100%", ThunarActions.Expand("cat %f 100%%", context.Targets));
    }

    [Fact]
    public void Desktop_exec_runs_once_per_item_only_for_single_item_codes()
    {
        Assert.True(ActionRunner.TakesOneItem("tool %f"));
        Assert.False(ActionRunner.TakesOneItem("tool %F"));
        Assert.False(ActionRunner.TakesOneItem("tool"));
    }

    // ---- Built-in stand-ins

    private static DesktopAppDatabase Apps(params (string Id, string Name, string Exec)[] apps) =>
        new(apps.Select(a => new DesktopEntry(a.Id, "/usr/share/applications/" + a.Id, a.Name, a.Exec, a.Id, [], false, false, false)), []);

    private static BuiltInActions BuiltIn(DesktopAppDatabase apps, params string[] programs) =>
        new(() => apps, _ => FileSurfer.Core.Models.SimpleResult.Ok(), p => programs.Contains(p));

    [Fact]
    public void Open_with_Code_shows_for_files_folders_and_the_background_when_installed()
    {
        BuiltInActions builtIn = BuiltIn(Apps(("code.desktop", "Visual Studio Code", "/usr/share/code/code %F")));

        Assert.Contains("Open with Code", builtIn.Items(Context(File("a.txt"))).Select(i => i.Title));
        Assert.Contains("Open with Code", builtIn.Items(Context(Folder("src"))).Select(i => i.Title));
        Assert.Contains("Open with Code", builtIn.Items(Background()).Select(i => i.Title));
        Assert.DoesNotContain("Open with Code", BuiltIn(Apps()).Items(Background()).Select(i => i.Title));
    }

    [Fact]
    public void Git_jetbrains_and_7zip_entries_appear_when_their_programs_do()
    {
        BuiltInActions builtIn = BuiltIn(
            Apps(("jetbrains-idea-ce.desktop", "IntelliJ IDEA Community Edition", "idea %f"), ("jetbrains-toolbox.desktop", "JetBrains Toolbox", "toolbox")),
            "git", "7z"
        );
        string folder = Folder("proj");

        List<string> folderTitles = builtIn.Items(Context(folder)).Select(i => i.Title).ToList();
        Assert.Contains("Open Folder as IntelliJ IDEA Community Edition Project", folderTitles);
        Assert.DoesNotContain(folderTitles, t => t.Contains("Toolbox"));
        Assert.Contains("Git Bash Here", folderTitles);

        ShellMenuItem sevenZip = builtIn.Items(Context(File("backup.7z"))).Single(i => i.Title == "7-Zip");
        Assert.Equal(["Extract Here", "Extract to \"backup/\"", "Test archive", "Add to \"backup.7z\"", "Add to \"backup.zip\""], sevenZip.Children!.Select(c => c.Title));
    }

    [Fact]
    public void Compare_needs_two_or_three_items_of_one_kind()
    {
        BuiltInActions builtIn = BuiltIn(Apps(), "meld");

        Assert.Contains("Compare with Meld", builtIn.Items(Context(File("a.txt"), File("b.txt"))).Select(i => i.Title));
        Assert.DoesNotContain("Compare with Meld", builtIn.Items(Context(File("c.txt"))).Select(i => i.Title));
        Assert.DoesNotContain("Compare with Meld", builtIn.Items(Context(File("d.txt"), Folder("e"))).Select(i => i.Title));
    }

    [Fact]
    public void A_built_in_entry_the_system_already_offers_is_left_out_and_wine_twins_are_marked()
    {
        ShellMenuItem system = ShellMenuItem.Command("Open in VS Code", null, () => FileSurfer.Core.Models.SimpleResult.Ok());
        ShellMenuItem builtIn = ShellMenuItem.Command("Open with Code", null, () => FileSurfer.Core.Models.SimpleResult.Ok())
            with { Origin = ShellMenuOrigin.BuiltIn, Aliases = ["Open in VS Code"] };
        ShellMenuItem gitGui = ShellMenuItem.Command("Git GUI Here", null, () => FileSurfer.Core.Models.SimpleResult.Ok()) with { Origin = ShellMenuOrigin.BuiltIn };
        ShellMenuItem wine = ShellMenuItem.Command("Git GUI Here", null, () => FileSurfer.Core.Models.SimpleResult.Ok()) with { Origin = ShellMenuOrigin.Wine };

        Assert.Equal(
            ["Open in VS Code", "Git GUI Here", "Git GUI Here (Wine)"],
            CompositeShellMenuProvider.Merge([system, builtIn, gitGui, wine]).Select(i => i.Title)
        );
    }

    [Fact]
    public void New_archives_are_named_like_7zip_names_them()
    {
        ActionContext one = Context(File("notes.txt"));
        Assert.Equal("notes", BuiltInActions.ArchiveBaseName(one.Targets, _dir));
        ActionContext many = Context(File("x.txt"), File("y.txt"));
        Assert.Equal(Path.GetFileName(_dir), BuiltInActions.ArchiveBaseName(many.Targets, _dir));
    }
}
