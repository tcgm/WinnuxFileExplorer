using FileSurfer.Core.Models;

namespace Tests.Core;

public class XdgUserDirsTests
{
    private const string Home = "/home/ana";

    [Fact]
    public void Reads_home_relative_and_absolute_entries()
    {
        const string text = """
            # This file is written by xdg-user-dirs-update
            XDG_DESKTOP_DIR="$HOME/Desktop"
            XDG_DOWNLOAD_DIR="$HOME/Téléchargements"
            XDG_MUSIC_DIR="/data/music/"
            """;

        IReadOnlyDictionary<string, string> dirs = XdgUserDirs.Parse(text, Home);

        Assert.Equal("/home/ana/Desktop", dirs["XDG_DESKTOP_DIR"]);
        Assert.Equal("/home/ana/Téléchargements", dirs["XDG_DOWNLOAD_DIR"]);
        Assert.Equal("/data/music", dirs["XDG_MUSIC_DIR"]);
    }

    [Theory]
    [InlineData("XDG_DOWNLOAD_DIR=\"$HOME/\"")] // disabled: points at home itself
    [InlineData("XDG_DOWNLOAD_DIR=\"relative/path\"")] // not allowed by the spec
    [InlineData("XDG_DOWNLOAD_DIR=$HOME/Downloads")] // unquoted
    [InlineData("  # XDG_DOWNLOAD_DIR=\"$HOME/x\"")]
    public void Ignores_invalid_or_disabled_entries(string line) =>
        Assert.False(XdgUserDirs.Parse(line, Home).ContainsKey("XDG_DOWNLOAD_DIR"));

    [Fact]
    public void Handles_windows_line_endings() =>
        Assert.Equal("/home/ana/Downloads", XdgUserDirs.Parse("XDG_DOWNLOAD_DIR=\"$HOME/Downloads\"\r\n", Home)["XDG_DOWNLOAD_DIR"]);
}
