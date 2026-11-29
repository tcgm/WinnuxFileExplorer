using FileSurfer.Linux.Models.FileInformation;

namespace Tests.Linux;

public class IconThemeTests
{
    private static Func<string, string?> Files(params (string Name, string Text)[] files) =>
        name => files.FirstOrDefault(f => f.Name == name).Text;

    [Fact]
    public void KDE_reads_kdeglobals()
    {
        Func<string, string?> config = Files(
            ("kdeglobals", "[General]\nColorScheme=Breeze\n\n[Icons]\nTheme=breeze-dark\n"),
            ("gtk-3.0/settings.ini", "[Settings]\ngtk-icon-theme-name=Adwaita\n")
        );

        Assert.Equal("breeze-dark", IconTheme.FromConfigFiles("KDE", config));
        Assert.Equal("Adwaita", IconTheme.FromConfigFiles("XFCE", config));
    }

    [Fact]
    public void GTK4_settings_win_over_GTK3_and_quotes_are_dropped() =>
        Assert.Equal(
            "Papirus",
            IconTheme.FromConfigFiles(
                "X-Cinnamon",
                Files(("gtk-4.0/settings.ini", "[Settings]\ngtk-icon-theme-name=\"Papirus\"\n"), ("gtk-3.0/settings.ini", "[Settings]\ngtk-icon-theme-name=Mint-Y\n"))
            )
        );

    [Fact]
    public void Nothing_configured_gives_null() => Assert.Null(IconTheme.FromConfigFiles("GNOME", Files()));

    [Fact]
    public void Chain_follows_inherits_breadth_first_and_ends_with_hicolor()
    {
        Func<string, string?> index = Files(
            ("Yaru", "[Icon Theme]\nName=Yaru\nInherits=Humanity,Adwaita\n"),
            ("Humanity", "[Icon Theme]\nInherits=Adwaita,hicolor\n"),
            ("Adwaita", "[Icon Theme]\nInherits=hicolor\n")
        );

        Assert.Equal(["Yaru", "Humanity", "Adwaita", "hicolor"], IconTheme.Chain("Yaru", index));
    }

    [Fact]
    public void Chain_survives_cycles_and_missing_themes()
    {
        Func<string, string?> index = Files(("A", "[Icon Theme]\nInherits=B\n"), ("B", "[Icon Theme]\nInherits=A,Missing\n"));

        Assert.Equal(["A", "B", "Missing", "hicolor"], IconTheme.Chain("A", index));
        Assert.Equal(["hicolor"], IconTheme.Chain(null, index));
    }

    [Theory]
    [InlineData("image-webp", "image-x-generic")]
    [InlineData("audio-flac", "audio-x-generic")]
    [InlineData("application-x-7z-compressed", "package-x-generic")]
    [InlineData("application-x-executable", null)]
    [InlineData("application-vnd.foo", "text-x-generic")]
    public void Generic_fallbacks(string mime, string? generic)
    {
        IReadOnlyList<string> names = IconTheme.FallbackNames(mime);

        Assert.Equal(mime, names[0]);
        if (generic is null)
            Assert.Single(names);
        else
            Assert.Equal(generic, names[1]);
    }

    [Fact]
    public void Paths_are_ranked_by_theme_chain()
    {
        IconPath hicolor = new(64, 500, "hicolor/64x64/mimetypes", "/usr/share/icons/", "/usr/share/icons/hicolor/64x64/mimetypes");
        IconPath adwaita = new(64, 10, "Adwaita/64x64/mimetypes", "/usr/share/icons/", "/usr/share/icons/Adwaita/64x64/mimetypes");
        IconPath yaru = new(64, 5, "Yaru/64x64/mimetypes", "/usr/share/icons/", "/usr/share/icons/Yaru/64x64/mimetypes");
        IconPath other = new(64, 900, "Papirus/64x64/mimetypes", "/usr/share/icons/", "/usr/share/icons/Papirus/64x64/mimetypes");
        List<IconPath> paths = [other, hicolor, adwaita, yaru];

        paths.Sort(new IconPathComparer(["Yaru", "Adwaita", "hicolor"]));

        Assert.Equal([yaru, adwaita, hicolor, other], paths);
    }
}
