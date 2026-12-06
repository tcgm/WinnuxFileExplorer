using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Linux.Services.Shell;

namespace FileSurfer.Linux.Models.FileInformation;

/// <summary>
/// Represents a discovered icon directory with metadata used for ranking.
/// </summary>
public sealed record IconPath(
    int Size,
    int IconCount,
    string RestOfPath,
    string BaseDir,
    string PathToIcons
);

/// <summary>
/// Compares icon search directories to prioritize theme, density, and size quality.
/// </summary>
public sealed class IconPathComparer : IComparer<IconPath>
{
    private readonly string? _theme;
    private readonly IReadOnlyList<string> _chain;

    /// <summary>
    /// Creates a comparer that prefers paths matching the specified icon theme.
    /// </summary>
    public IconPathComparer(string? theme)
        : this(theme is null ? [] : [theme]) { }

    /// <summary>
    /// Creates a comparer that orders paths by their theme's position in
    /// <paramref name="themeChain"/> (the theme, what it inherits, hicolor); themes outside the
    /// chain come last.
    /// </summary>
    public IconPathComparer(IReadOnlyList<string> themeChain)
    {
        _chain = themeChain;
        _theme = themeChain.Count > 0 ? themeChain[0] : null;
    }

    // The theme directory an icon path belongs to: the first segment under the base dir.
    private int ChainRank(IconPath path)
    {
        string first = path.RestOfPath.TrimStart('/', '\\').Split('/', '\\')[0];
        for (int i = 0; i < _chain.Count; i++)
            if (string.Equals(_chain[i], first, StringComparison.Ordinal))
                return i;
        return int.MaxValue;
    }

    public int Compare(IconPath? a, IconPath? b)
    {
        if (ReferenceEquals(a, b))
            return 0;

        if (a is null || b is null)
            return a is null ? -1 : 1;

        if (_chain.Count > 1)
        {
            int rankA = ChainRank(a);
            int rankB = ChainRank(b);
            if (rankA != rankB)
                return rankA < rankB ? -1 : 1;
        }

        bool aIsTheme =
            _theme is not null
            && a.RestOfPath.Contains(
                $"{LocalPathTools.DirSeparator}{_theme}{LocalPathTools.DirSeparator}"
            );
        bool bIsTheme =
            _theme is not null
            && b.RestOfPath.Contains(
                $"{LocalPathTools.DirSeparator}{_theme}{LocalPathTools.DirSeparator}"
            );
        if (aIsTheme != bIsTheme)
            return aIsTheme ? -1 : 1;

        bool aContainsTheme = _theme is not null && a.RestOfPath.Contains(_theme);
        bool bContainsTheme = _theme is not null && b.RestOfPath.Contains(_theme);
        if (aContainsTheme != bContainsTheme)
            return aContainsTheme ? -1 : 1;

        if (a.IconCount != b.IconCount)
            return a.IconCount > b.IconCount ? -1 : 1;

        bool aIsLocal = a.BaseDir.Contains(
            $"{LocalPathTools.DirSeparator}home{LocalPathTools.DirSeparator}"
        );
        bool bIsLocal = b.BaseDir.Contains(
            $"{LocalPathTools.DirSeparator}home{LocalPathTools.DirSeparator}"
        );
        if (aIsLocal != bIsLocal)
            return aIsLocal ? -1 : 1;

        if (a.Size != b.Size)
            return a.Size < b.Size ? -1 : 1;

        return 0;
    }
}

/// <summary>
/// Discovers and ranks Linux icon theme directories for MIME icon lookup.
/// </summary>
internal static class IconPathResolver
{
    // Smaller bitmaps would be blurry when shown at icon size.
    private const int MinimumSize = 48;
    private static readonly IReadOnlyList<string> BaseIconDirs = GetBaseIconDirs();
    private static readonly IReadOnlyList<string> SupportedExtensions = ["svg", "png"];

    private static List<string> GetBaseIconDirs() =>
        IconTheme.BaseDirs(
                Environment.GetEnvironmentVariable,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify)
            )
            .Where(Directory.Exists)
            .ToList();

    /// <summary>
    /// The folders app icons without a theme are in (<c>/usr/share/pixmaps</c>, and the host's
    /// inside a Flatpak).
    /// </summary>
    internal static IReadOnlyList<string> PixmapDirs { get; } =
        Environment.GetEnvironmentVariable("FLATPAK_ID") is { Length: > 0 }
            ? ["/usr/share/pixmaps", "/run/host/usr/share/pixmaps"]
            : ["/usr/share/pixmaps"];

    // The desktop's icon theme. Native: KDE and GTK settings files (all desktops but GNOME),
    // else GNOME's gsettings. In a Flatpak gsettings would read the sandbox's defaults, so the
    // Settings portal (which answers with the host's GNOME settings) is asked instead.
    private static string? GetCurrentTheme(IShellHandler shellHandler)
    {
        string configHome = KnownFolders.ConfigHome;
        string? desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP");
        bool gnome = (desktop ?? string.Empty).Contains("GNOME", StringComparison.OrdinalIgnoreCase);

        if (!gnome && IconTheme.FromConfigFiles(desktop, file => ReadConfig(configHome, file)) is { } configured)
            return configured;

        if (Environment.GetEnvironmentVariable("FLATPAK_ID") is { Length: > 0 })
        {
            if (PortalSettings.ReadString("org.gnome.desktop.interface", "icon-theme", TimeSpan.FromSeconds(1)) is { Length: > 0 } portal)
                return portal;
        }
        else
        {
            ValueResult<string> result = shellHandler.ExecuteCommand(
                "gsettings",
                "get",
                "org.gnome.desktop.interface",
                "icon-theme"
            );
            if (result.IsOk && !string.IsNullOrEmpty(result.Value))
                return result.Value.Trim().Trim('\'');
        }

        return IconTheme.FromConfigFiles(desktop, file => ReadConfig(configHome, file));
    }

    private static string? ReadConfig(string configHome, string file)
    {
        try
        {
            string path = Path.Combine(configHome, file);
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Returns ordered icon search paths based on the active desktop theme and path quality.
    /// </summary>
    internal static List<string> GetSearchPaths(IShellHandler shellHandler)
    {
        string? theme = GetCurrentTheme(shellHandler);
        IReadOnlyList<string> chain = IconTheme.Chain(theme, t => IconTheme.ReadIndexTheme(BaseIconDirs, t));
        List<IconPath> result = SearchPaths();

        result.Sort(new IconPathComparer(chain));
        return result.Select(iconPath => iconPath.PathToIcons).Distinct().ToList();
    }

    // Every "mimetypes" icon directory of every installed theme (ranked afterwards by theme
    // chain, density and size). Directories used to qualify only by containing text-plain, which
    // current Adwaita doesn't ship (it uses text-x-generic), so GNOME got no themed icons at all.
    private static List<IconPath> SearchPaths()
    {
        List<IconPath> result = new();
        foreach (string baseIconDir in BaseIconDirs)
        {
            IEnumerable<string> mimeDirs;
            try
            {
                mimeDirs = Directory.EnumerateDirectories(
                    baseIconDir,
                    "mimetypes",
                    new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }
                );
            }
            catch (Exception)
            {
                continue;
            }

            foreach (string dir in mimeDirs)
                if (TryGetIconPath(dir, baseIconDir, out IconPath? iconPath))
                    result.Add(iconPath!);
        }
        return result;
    }

    private static bool TryGetIconPath(string mimeDir, string baseIconDir, out IconPath? iconPath)
    {
        iconPath = null;
        string restOfPath = mimeDir[baseIconDir.Length..];
        if (restOfPath.Contains('@'))
            return false; // HiDPI duplicates

        // GetSize reads the size from the directory above the file; give it a file-like path.
        int size = GetSize(Path.Combine(restOfPath, "x"));
        if (size < MinimumSize)
            return false;

        int iconCount;
        try
        {
            iconCount = Directory.EnumerateFiles(mimeDir).Count(f => !f.Contains("-symbolic", StringComparison.Ordinal));
        }
        catch (Exception)
        {
            return false;
        }
        if (iconCount == 0)
            return false;

        iconPath = new IconPath(size, iconCount, restOfPath, baseIconDir, mimeDir);
        return true;
    }

    private static int GetSize(string restOfPath)
    {
        while (Path.GetDirectoryName(restOfPath) is string dirName)
        {
            string fileName = Path.GetFileName(dirName);
            if (string.Equals(fileName, "scalable", StringComparison.OrdinalIgnoreCase))
                return int.MaxValue;

            if (uint.TryParse(fileName, out uint size))
                return (int)size;

            int index = fileName.IndexOf('x');
            if (
                index != -1
                && uint.TryParse(fileName[..index], out uint width)
                && uint.TryParse(fileName[(index + 1)..], out uint height)
            )
                return (int)Math.Min(width, height);

            restOfPath = dirName;
        }
        return -1;
    }
}
