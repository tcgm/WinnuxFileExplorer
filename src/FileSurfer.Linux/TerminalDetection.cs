using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileSurfer.Linux;

/// <summary>
/// Picks the terminal "Open terminal here" uses, in this order: <c>$TERMINAL</c>, the desktop's
/// own terminal (GNOME: Ptyxis / Console / GNOME Terminal; KDE: Konsole; ...), the
/// <c>xdg-terminal-exec</c> default-terminal launcher, then a list of common terminals.
/// </summary>
/// <remarks>
/// Arguments are what goes before the folder path. An empty argument string means the terminal
/// has no "start in this folder" option: it is started with the folder as its working directory
/// instead (xterm, xdg-terminal-exec, Debian's x-terminal-emulator).
/// </remarks>
public static class TerminalDetection
{
    /// <summary>
    /// Known terminals and their "start in folder" option.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> KnownTerminals = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ptyxis"] = "--working-directory",
        ["kgx"] = "--working-directory",
        ["gnome-terminal"] = "--working-directory",
        ["konsole"] = "--workdir",
        ["xfce4-terminal"] = "--working-directory",
        ["mate-terminal"] = "--working-directory",
        ["lxterminal"] = "--working-directory",
        ["qterminal"] = "--workdir",
        ["tilix"] = "--working-directory",
        ["terminator"] = "--working-directory",
        ["deepin-terminal"] = "-w",
        ["cosmic-term"] = string.Empty,
        ["wezterm"] = "start --cwd",
        ["kitty"] = "--directory",
        ["alacritty"] = "--working-directory",
        ["foot"] = "--working-directory",
        ["xdg-terminal-exec"] = string.Empty,
        ["x-terminal-emulator"] = string.Empty,
        ["xterm"] = string.Empty,
    };

    // The terminal each desktop ships, most current first.
    private static readonly (string Desktop, string[] Terminals)[] DesktopTerminals =
    [
        ("GNOME", ["ptyxis", "kgx", "gnome-terminal"]),
        ("KDE", ["konsole"]),
        ("XFCE", ["xfce4-terminal"]),
        ("MATE", ["mate-terminal"]),
        ("LXQT", ["qterminal"]),
        ("LXDE", ["lxterminal"]),
        ("X-CINNAMON", ["gnome-terminal"]),
        ("CINNAMON", ["gnome-terminal"]),
        ("COSMIC", ["cosmic-term"]),
        ("DEEPIN", ["deepin-terminal"]),
    ];

    private static readonly string[] FallbackOrder =
    [
        "xdg-terminal-exec",
        "ptyxis",
        "kgx",
        "gnome-terminal",
        "konsole",
        "xfce4-terminal",
        "mate-terminal",
        "tilix",
        "terminator",
        "qterminal",
        "lxterminal",
        "wezterm",
        "kitty",
        "alacritty",
        "foot",
        "x-terminal-emulator",
        "xterm",
    ];

    /// <summary>
    /// Chooses a terminal.
    /// </summary>
    /// <param name="isInstalled">Whether a program is on PATH.</param>
    /// <param name="terminalVariable">The <c>$TERMINAL</c> environment variable.</param>
    /// <param name="currentDesktop">The <c>$XDG_CURRENT_DESKTOP</c> environment variable.</param>
    /// <returns>The program and its "start in folder" option, or empty strings if none.</returns>
    public static (string Executable, string Args) Choose(
        Func<string, bool> isInstalled,
        string? terminalVariable,
        string? currentDesktop
    )
    {
        // $TERMINAL may be a name or a full path; unknown terminals start in the folder as cwd.
        if (!string.IsNullOrWhiteSpace(terminalVariable))
        {
            string program = terminalVariable.Trim();
            if (isInstalled(program))
                return (program, KnownTerminals.GetValueOrDefault(Path.GetFileName(program), string.Empty));
        }

        IEnumerable<string> desktops = (currentDesktop ?? string.Empty)
            .Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.ToUpperInvariant());
        foreach (string desktop in desktops)
            foreach ((string name, string[] terminals) in DesktopTerminals)
                if (name == desktop)
                    foreach (string terminal in terminals)
                        if (isInstalled(terminal))
                            return (terminal, KnownTerminals[terminal]);

        foreach (string terminal in FallbackOrder)
            if (isInstalled(terminal))
                return (terminal, KnownTerminals[terminal]);

        return (string.Empty, string.Empty);
    }
}
