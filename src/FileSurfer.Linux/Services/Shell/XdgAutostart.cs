using System;
using System.IO;
using FileSurfer.Core;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Linux.Services.PackageInstaller;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// Starts the app in the background at login from an XDG autostart entry
/// (<c>$XDG_CONFIG_HOME/autostart</c>), which GNOME, KDE, Xfce, Cinnamon and MATE all run. An
/// entry the user turned off in their desktop's startup settings (<c>Hidden=true</c> or
/// <c>X-GNOME-Autostart-enabled=false</c>) is left as it is.
/// </summary>
public sealed class XdgAutostart : IAutostart
{
    /// <summary>
    /// The entry's file name.
    /// </summary>
    public const string FileName = "winnux-explorer-background.desktop";

    private readonly string _directory;

    /// <param name="configHome">The XDG config folder (tests use their own); by default
    /// <c>$XDG_CONFIG_HOME</c> or <c>~/.config</c>.</param>
    public XdgAutostart(string? configHome = null)
    {
        configHome ??= Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        _directory = Path.Combine(configHome, "autostart");
    }

    /// <summary>
    /// The entry's path.
    /// </summary>
    public string EntryPath => Path.Combine(_directory, FileName);

    /// <summary>
    /// The entry written for <paramref name="executablePath"/>.
    /// </summary>
    public static string EntryFor(string executablePath) =>
        "[Desktop Entry]\n"
        + "Type=Application\n"
        + "Name=Winnux Explorer (background)\n"
        + "Comment=Keeps Winnux Explorer ready so its windows open instantly\n"
        + $"Exec={DesktopEntryWriter.QuoteExecArgument(executablePath)} {BackgroundInstance.BackgroundFlag}\n"
        + "NoDisplay=true\n"
        + "Terminal=false\n"
        + "X-GNOME-Autostart-enabled=true\n";

    public void Enable(string executablePath)
    {
        string entry = EntryFor(executablePath);
        if (File.Exists(EntryPath))
        {
            string existing = File.ReadAllText(EntryPath);
            if (existing == entry || TurnedOff(existing))
                return;
        }
        Directory.CreateDirectory(_directory);
        string temp = EntryPath + ".tmp";
        File.WriteAllText(temp, entry);
        File.Move(temp, EntryPath, overwrite: true);
    }

    public void Disable() => File.Delete(EntryPath);

    /// <summary>
    /// Whether the entry was turned off in the desktop's startup settings.
    /// </summary>
    public static bool TurnedOff(string entry)
    {
        foreach (string line in entry.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Equals("Hidden=true", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("X-GNOME-Autostart-enabled=false", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
