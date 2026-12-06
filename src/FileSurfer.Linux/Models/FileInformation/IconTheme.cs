using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileSurfer.Linux.Models.FileInformation;

/// <summary>
/// The user's icon theme and its fallbacks, per the freedesktop.org Icon Theme specification:
/// the theme named by the desktop, then the themes it <c>Inherits</c> (breadth-first), then
/// <c>hicolor</c>, which every theme falls back to.
/// </summary>
public static class IconTheme
{
    public const string Fallback = "hicolor";

    /// <summary>
    /// Reads the configured icon theme from desktop settings files: KDE's <c>kdeglobals</c>
    /// (<c>[Icons] Theme=</c>) on KDE, otherwise GTK's <c>settings.ini</c>
    /// (<c>gtk-icon-theme-name=</c>), used by XFCE, MATE, Cinnamon, LXDE and others.
    /// </summary>
    /// <param name="currentDesktop"><c>$XDG_CURRENT_DESKTOP</c>.</param>
    /// <param name="readConfig">Reads a file under <c>$XDG_CONFIG_HOME</c> ("kdeglobals",
    /// "gtk-3.0/settings.ini"); <see langword="null"/> when missing.</param>
    public static string? FromConfigFiles(string? currentDesktop, Func<string, string?> readConfig)
    {
        bool kde = (currentDesktop ?? string.Empty).Contains("KDE", StringComparison.OrdinalIgnoreCase);
        string? fromKde = IniValue(readConfig("kdeglobals"), "Icons", "Theme");
        string? fromGtk =
            IniValue(readConfig("gtk-4.0/settings.ini"), "Settings", "gtk-icon-theme-name")
            ?? IniValue(readConfig("gtk-3.0/settings.ini"), "Settings", "gtk-icon-theme-name");
        return kde ? fromKde ?? fromGtk : fromGtk ?? fromKde;
    }

    /// <summary>
    /// Builds the lookup order for <paramref name="theme"/>: itself, the themes it inherits
    /// (breadth-first, each once), then <c>hicolor</c>.
    /// </summary>
    /// <param name="theme">The configured theme, or <see langword="null"/>.</param>
    /// <param name="readIndexTheme">Returns a theme's <c>index.theme</c> contents, or
    /// <see langword="null"/> if the theme isn't installed.</param>
    public static IReadOnlyList<string> Chain(string? theme, Func<string, string?> readIndexTheme)
    {
        List<string> chain = new();
        Queue<string> pending = new();
        if (!string.IsNullOrWhiteSpace(theme))
            pending.Enqueue(theme.Trim());

        while (pending.Count > 0 && chain.Count < 32)
        {
            string name = pending.Dequeue();
            if (chain.Contains(name, StringComparer.Ordinal))
                continue;
            chain.Add(name);

            string? inherits = IniValue(readIndexTheme(name), "Icon Theme", "Inherits");
            foreach (string parent in (inherits ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                pending.Enqueue(parent);
        }

        if (!chain.Contains(Fallback, StringComparer.Ordinal))
            chain.Add(Fallback);
        return chain;
    }

    /// <summary>
    /// Icon names to try for a MIME icon name (<c>image-x-foo</c>), most specific first: the
    /// type itself, its media type's generic icon (<c>image-x-generic</c>), then the
    /// shared-mime-info generic for documents (<c>text-x-generic</c>) or programs.
    /// </summary>
    public static IReadOnlyList<string> FallbackNames(string mimeIconName)
    {
        List<string> names = [mimeIconName];
        int dash = mimeIconName.IndexOf('-');
        string media = dash > 0 ? mimeIconName[..dash] : mimeIconName;
        string generic = media switch
        {
            "image" or "audio" or "video" or "text" or "font" or "model" => $"{media}-x-generic",
            "application" when mimeIconName.Contains("zip") || mimeIconName.Contains("compressed") || mimeIconName.Contains("tar") || mimeIconName.Contains("archive")
                => "package-x-generic",
            "application" when mimeIconName.Contains("executable") || mimeIconName.Contains("sharedlib")
                => "application-x-executable",
            _ => "text-x-generic",
        };
        if (generic != mimeIconName)
            names.Add(generic);
        return names;
    }

    /// <summary>
    /// Reads <c>key=value</c> from <c>[section]</c> of an ini-style file; <see langword="null"/>
    /// if absent.
    /// </summary>
    public static string? IniValue(string? text, string section, string key)
    {
        if (text is null)
            return null;

        bool inSection = false;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                inSection = string.Equals(line[1..^1], section, StringComparison.Ordinal);
                continue;
            }
            if (!inSection)
                continue;

            int eq = line.IndexOf('=');
            if (eq > 0 && string.Equals(line[..eq].Trim(), key, StringComparison.Ordinal))
            {
                string value = line[(eq + 1)..].Trim().Trim('"');
                return value.Length > 0 ? value : null;
            }
        }
        return null;
    }

    /// <summary>
    /// Reads a theme's index.theme from the standard icon directories.
    /// </summary>
    public static string? ReadIndexTheme(IEnumerable<string> baseDirs, string theme)
    {
        foreach (string dir in baseDirs)
        {
            string index = Path.Combine(dir, theme, "index.theme");
            try
            {
                if (File.Exists(index))
                    return File.ReadAllText(index);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Try the next directory.
            }
        }
        return null;
    }

    /// <summary>
    /// Where icon themes are looked for, per the Icon Theme specification: <c>~/.icons</c>, then
    /// <c>icons</c> in each XDG data folder. Inside a Flatpak the sandbox's
    /// <c>XDG_DATA_HOME</c> and <c>/usr/share</c> are its own, so the user's
    /// <c>~/.local/share/icons</c> and the host's themes (which Flatpak shows under
    /// <c>/run/host</c>) are added. Each ends with a separator.
    /// </summary>
    public static List<string> BaseDirs(Func<string, string?> env, string home)
    {
        bool flatpak = env("FLATPAK_ID") is { Length: > 0 };
        List<string> dataDirs = [];
        if (!flatpak && env("XDG_DATA_HOME") is { Length: > 0 } dataHome)
            dataDirs.Add(dataHome);
        dataDirs.Add(Path.Combine(home, ".local", "share"));
        dataDirs.AddRange(
            (env("XDG_DATA_DIRS") is { Length: > 0 } dirs ? dirs : "/usr/local/share:/usr/share")
                .Split(':', StringSplitOptions.RemoveEmptyEntries)
        );
        if (flatpak)
            dataDirs.AddRange(["/run/host/share", "/run/host/usr/share", "/run/host/usr/local/share"]);

        return new[] { Path.Combine(home, ".icons") }
            .Concat(dataDirs.Select(dir => Path.Combine(dir, "icons")))
            .Select(dir => dir.TrimEnd('/') + "/")
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}
