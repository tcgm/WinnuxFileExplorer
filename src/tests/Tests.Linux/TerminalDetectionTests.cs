using FileSurfer.Linux;

namespace Tests.Linux;

public class TerminalDetectionTests
{
    private static Func<string, bool> Installed(params string[] programs) => programs.Contains;

    [Fact]
    public void TERMINAL_wins_and_known_terminals_get_their_folder_option() =>
        Assert.Equal(("foot", "--working-directory"), TerminalDetection.Choose(Installed("foot", "konsole"), "foot", "KDE"));

    [Fact]
    public void Unknown_TERMINAL_is_used_with_the_folder_as_working_directory() =>
        Assert.Equal(("/opt/myterm/bin/myterm", ""), TerminalDetection.Choose(Installed("/opt/myterm/bin/myterm"), "/opt/myterm/bin/myterm", null));

    [Fact]
    public void A_TERMINAL_that_isnt_installed_is_ignored() =>
        Assert.Equal(("konsole", "--workdir"), TerminalDetection.Choose(Installed("konsole"), "ghostty", "KDE"));

    [Theory]
    [InlineData("GNOME", "ptyxis")]
    [InlineData("ubuntu:GNOME", "ptyxis")]
    [InlineData("KDE", "konsole")]
    [InlineData("XFCE", "xfce4-terminal")]
    public void The_desktops_own_terminal_comes_next(string desktop, string expected) =>
        Assert.Equal(
            expected,
            TerminalDetection.Choose(Installed("xterm", "ptyxis", "gnome-terminal", "konsole", "xfce4-terminal"), null, desktop).Executable
        );

    [Fact]
    public void GNOME_falls_back_from_Ptyxis_to_Console_to_GNOME_Terminal()
    {
        Assert.Equal("kgx", TerminalDetection.Choose(Installed("kgx", "gnome-terminal"), null, "GNOME").Executable);
        Assert.Equal("gnome-terminal", TerminalDetection.Choose(Installed("gnome-terminal"), null, "GNOME").Executable);
    }

    [Fact]
    public void Without_a_desktop_match_xdg_terminal_exec_is_preferred() =>
        Assert.Equal(("xdg-terminal-exec", ""), TerminalDetection.Choose(Installed("xterm", "xdg-terminal-exec", "kitty"), null, "sway"));

    [Fact]
    public void Xterm_is_the_last_resort() =>
        Assert.Equal(("xterm", ""), TerminalDetection.Choose(Installed("xterm"), null, null));

    [Fact]
    public void Nothing_installed_gives_empty() =>
        Assert.Equal(("", ""), TerminalDetection.Choose(Installed(), null, "GNOME"));
}
