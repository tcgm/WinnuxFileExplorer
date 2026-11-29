using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

public class DesktopAppsTests
{
    private static DesktopEntry App(string id, string name, string exec, params string[] mimes) =>
        new(id, $"/usr/share/applications/{id}", name, exec, "icon", mimes, false, false, false);

    [Fact]
    public void ParsesDesktopEntry_WithLocalizedName()
    {
        const string text = """
            [Desktop Entry]
            Type=Application
            Name=Text Editor
            Name[de]=Texteditor
            Exec=gnome-text-editor %U
            Icon=org.gnome.TextEditor
            MimeType=text/plain;text/markdown;
            [Desktop Action new-window]
            Name=New Window
            Exec=gnome-text-editor --new-window
            """;

        DesktopEntry? entry = DesktopEntry.Parse("org.gnome.TextEditor.desktop", "/x", text, "de_DE");

        Assert.NotNull(entry);
        Assert.Equal("Texteditor", entry.Name);
        Assert.Equal("gnome-text-editor %U", entry.Exec); // not the action's Exec
        Assert.Equal(["text/plain", "text/markdown"], entry.MimeTypes);
    }

    [Fact]
    public void NonApplicationsAreIgnored() =>
        Assert.Null(DesktopEntry.Parse("x.desktop", "/x", "[Desktop Entry]\nType=Link\nURL=https://x\nName=X", null));

    [Fact]
    public void AppsFor_DefaultFirst_ThenAdded_ThenDeclared_MinusRemoved()
    {
        DesktopEntry gedit = App("gedit.desktop", "Gedit", "gedit %F", "text/plain");
        DesktopEntry kate = App("kate.desktop", "Kate", "kate %U", "text/plain");
        DesktopEntry vim = App("vim.desktop", "Vim", "vim %F", "text/plain");
        DesktopEntry code = App("code.desktop", "Code", "code %F");
        MimeAppsList user = MimeAppsList.Parse("""
            [Default Applications]
            text/plain=kate.desktop;
            [Added Associations]
            text/plain=code.desktop;
            [Removed Associations]
            text/plain=vim.desktop;
            """);

        DesktopAppDatabase db = new([gedit, kate, vim, code], [user]);

        Assert.Equal(["kate.desktop", "code.desktop", "gedit.desktop"], db.AppsFor("text/plain").Select(a => a.Id));
        Assert.Equal("kate.desktop", db.DefaultFor("text/plain")?.Id);
    }

    [Fact]
    public void HigherPrecedenceListWins()
    {
        DesktopEntry a = App("a.desktop", "A", "a %f", "image/png");
        DesktopEntry b = App("b.desktop", "B", "b %f", "image/png");
        MimeAppsList user = MimeAppsList.Parse("[Default Applications]\nimage/png=b.desktop\n");
        MimeAppsList system = MimeAppsList.Parse("[Default Applications]\nimage/png=a.desktop\n");

        Assert.Equal("b.desktop", new DesktopAppDatabase([a, b], [user, system]).DefaultFor("image/png")?.Id);
    }

    [Fact]
    public void Expand_ReplacesFieldCodes()
    {
        DesktopEntry app = App("viewer.desktop", "Image Viewer", "viewer --title=\"%c\" %i %U %%done");

        IReadOnlyList<string> args = DesktopExec.Expand(app, "/home/me/My Photo.png");

        Assert.Equal(
            ["viewer", "--title=Image Viewer", "--icon", "icon", "file:///home/me/My%20Photo.png", "%done"],
            args
        );
    }

    [Fact]
    public void Tokenize_HandlesQuotesAndEscapes() =>
        Assert.Equal(
            ["sh", "-c", "echo \"hi\" $HOME", "%f"],
            DesktopExec.Tokenize("sh -c \"echo \\\"hi\\\" \\$HOME\" %f")
        );

    [Fact]
    public void Expand_PassesPathWithSpacesAsOneArgument() =>
        Assert.Equal(["gedit", "/tmp/a b.txt"], DesktopExec.Expand(App("g.desktop", "G", "gedit %F"), "/tmp/a b.txt"));
}
