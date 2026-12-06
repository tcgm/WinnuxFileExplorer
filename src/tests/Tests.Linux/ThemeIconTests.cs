using FileSurfer.Linux.Models.FileInformation;
using SkiaSharp;

namespace Tests.Linux;

/// <summary>
/// Icons from the user's icon theme: where themes are looked for (native and Flatpak), the
/// special folders' icon names, and SVG icons drawn in-process.
/// </summary>
public sealed class ThemeIconTests
{
    private static Func<string, string?> Env(params (string Name, string Value)[] vars) =>
        name => vars.FirstOrDefault(v => v.Name == name).Value;

    [Fact]
    public void Native_icon_folders_follow_the_spec_order()
    {
        Assert.Equal(
            ["/home/u/.icons/", "/home/u/.local/share/icons/", "/usr/local/share/icons/", "/usr/share/icons/"],
            IconTheme.BaseDirs(Env(), "/home/u")
        );
        Assert.Equal(
            ["/home/u/.icons/", "/data/icons/", "/home/u/.local/share/icons/", "/opt/share/icons/", "/var/lib/flatpak/exports/share/icons/"],
            IconTheme.BaseDirs(Env(("XDG_DATA_HOME", "/data"), ("XDG_DATA_DIRS", "/opt/share:/var/lib/flatpak/exports/share/")), "/home/u")
        );
    }

    [Fact]
    public void In_a_flatpak_the_hosts_themes_and_the_users_own_are_searched()
    {
        List<string> dirs = IconTheme.BaseDirs(
            Env(
                ("FLATPAK_ID", "io.github.tcgm.WinnuxExplorer"),
                ("XDG_DATA_HOME", "/home/u/.var/app/io.github.tcgm.WinnuxExplorer/data"),
                ("XDG_DATA_DIRS", "/app/share:/usr/share:/run/host/share")
            ),
            "/home/u"
        );

        Assert.DoesNotContain("/home/u/.var/app/io.github.tcgm.WinnuxExplorer/data/icons/", dirs);
        Assert.Contains("/home/u/.local/share/icons/", dirs);
        Assert.Contains("/run/host/usr/share/icons/", dirs);
        Assert.Single(dirs, "/run/host/share/icons/");
    }

    [Fact]
    public void Without_user_dirs_the_default_folders_get_their_icons()
    {
        IReadOnlyDictionary<string, string> icons = LinuxIconProvider.SpecialFolderIcons(null, "/home/u/");

        Assert.Equal("user-home", icons["/home/u"]);
        Assert.Equal("user-desktop", icons["/home/u/Desktop"]);
        Assert.Equal("folder-download", icons["/home/u/Downloads"]);
        Assert.Equal("folder-publicshare", icons["/home/u/Public"]);
    }

    [Fact]
    public void User_dirs_decide_which_folders_are_special()
    {
        Dictionary<string, string> userDirs = new()
        {
            ["XDG_DOWNLOAD_DIR"] = "/home/u/Téléchargements",
            ["XDG_MUSIC_DIR"] = "/mnt/music/",
        };

        IReadOnlyDictionary<string, string> icons = LinuxIconProvider.SpecialFolderIcons(userDirs, "/home/u");

        Assert.Equal("folder-download", icons["/home/u/Téléchargements"]);
        Assert.Equal("folder-music", icons["/mnt/music"]);
        Assert.False(icons.ContainsKey("/home/u/Downloads"));
        Assert.Equal(3, icons.Count); // home, Downloads and Music
    }

    [Fact]
    public void Svg_icons_are_drawn_without_resvg_fitted_and_centred()
    {
        string svg = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".svg");
        File.WriteAllText(
            svg,
            """<svg xmlns="http://www.w3.org/2000/svg" width="16" height="8" viewBox="0 0 16 8"><rect width="16" height="8" fill="#ff0000"/></svg>"""
        );
        try
        {
            byte[]? png = SvgHelper.RenderPng(svg, 32);

            Assert.NotNull(png);
            using SKBitmap bitmap = SKBitmap.Decode(png);
            Assert.Equal((32, 32), (bitmap.Width, bitmap.Height));
            Assert.Equal(SKColors.Red, bitmap.GetPixel(16, 16));
            Assert.Equal(0, bitmap.GetPixel(16, 2).Alpha); // 2:1, so empty above and below
        }
        finally
        {
            File.Delete(svg);
        }
    }

    [Fact]
    public void An_unreadable_svg_gives_null() =>
        Assert.Null(SvgHelper.RenderPng(Path.Combine(Path.GetTempPath(), "missing-" + Path.GetRandomFileName() + ".svg"), 32));
}
