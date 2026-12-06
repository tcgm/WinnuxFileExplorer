using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace FileSurfer.Linux.Services.Shell.ShellMenus;

/// <summary>
/// A Wine prefix and how to run a Windows program in it.
/// </summary>
/// <param name="Name">For telling prefixes apart ("Default", "Bottles: Office"...).</param>
/// <param name="Path">The prefix folder (holding <c>system.reg</c> and <c>drive_c</c>).</param>
/// <param name="Launcher">What runs a Windows program there, before the program's path and
/// arguments (e.g. <c>wine</c>, or a runner's <c>bin/wine</c>).</param>
public sealed record WinePrefix(string Name, string Path, IReadOnlyList<string> Launcher)
{
    /// <summary>
    /// The environment the launcher needs (the prefix, for plain wine).
    /// </summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// The Windows path Wine gives a Unix path: through the prefix's drive letters
    /// (<c>dosdevices/c:</c> → <c>drive_c</c>, <c>z:</c> → <c>/</c>), the longest match winning.
    /// </summary>
    public string ToWindowsPath(string unixPath) => ToWindowsPath(unixPath, DriveLetters());

    public static string ToWindowsPath(string unixPath, IReadOnlyList<(char Letter, string Target)> drives)
    {
        foreach ((char letter, string target) in drives.OrderByDescending(d => d.Target.Length))
        {
            string root = target.TrimEnd('/');
            if (unixPath == root || unixPath.StartsWith(root + "/", StringComparison.Ordinal) || root.Length == 0)
            {
                string rest = unixPath[root.Length..].TrimStart('/');
                return char.ToUpperInvariant(letter) + ":\\" + rest.Replace('/', '\\');
            }
        }
        return "Z:" + unixPath.Replace('/', '\\');
    }

    private IReadOnlyList<(char, string)>? _drives;

    private IReadOnlyList<(char, string)> DriveLetters()
    {
        if (_drives is not null)
            return _drives;
        List<(char, string)> drives = new();
        string dosdevices = System.IO.Path.Combine(Path, "dosdevices");
        try
        {
            foreach (string link in Directory.Exists(dosdevices) ? Directory.GetFileSystemEntries(dosdevices) : [])
            {
                string name = System.IO.Path.GetFileName(link);
                if (name.Length != 2 || name[1] != ':' || !char.IsLetter(name[0]))
                    continue;
                if (new FileInfo(link).LinkTarget is { } target)
                    drives.Add((name[0], System.IO.Path.GetFullPath(target, dosdevices)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fall back to the defaults below.
        }
        if (drives.Count == 0)
            drives.AddRange([('c', System.IO.Path.Combine(Path, "drive_c")), ('z', "/")]);
        return _drives = drives;
    }

    /// <summary>
    /// The Windows user's profile folder in the prefix (C:\users\&lt;name&gt;).
    /// </summary>
    public string WindowsUserName()
    {
        string users = System.IO.Path.Combine(Path, "drive_c", "users");
        try
        {
            if (Directory.Exists(users)
                && Directory.GetDirectories(users).Select(System.IO.Path.GetFileName).FirstOrDefault(n => n is not ("Public" or "public" or "Default")) is { } name)
                return name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Use the Unix user name, which Wine uses by default.
        }
        return System.Environment.UserName;
    }
}

/// <summary>
/// Finds the user's Wine prefixes: <c>$WINEPREFIX</c> and <c>~/.wine</c>, Bottles' bottles
/// (native and Flatpak), Lutris games' prefixes and PlayOnLinux's.
/// </summary>
public static class WinePrefixes
{
    public static IReadOnlyList<WinePrefix> Find(string home, Func<string, string?> env, Func<string, bool> onPath)
    {
        List<WinePrefix> prefixes = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        void Add(WinePrefix prefix)
        {
            string full = prefix.Path.TrimEnd('/');
            if (File.Exists(System.IO.Path.Combine(full, "system.reg")) && seen.Add(full))
                prefixes.Add(prefix with { Path = full });
        }

        bool wine = onPath("wine");
        WinePrefix Plain(string name, string path) =>
            new(name, path, ["wine"]) { Environment = new Dictionary<string, string> { ["WINEPREFIX"] = path } };

        if (wine && env("WINEPREFIX") is { Length: > 0 } custom)
            Add(Plain("Wine", custom));
        if (wine)
            Add(Plain("Wine", System.IO.Path.Combine(home, ".wine")));

        // Bottles: each bottle's bottle.yml names its runner. The Flatpak's bottles are run
        // through bottles-cli inside it, since its runners need the Flatpak's libraries.
        string nativeBottles = System.IO.Path.Combine(home, ".local", "share", "bottles");
        foreach (string bottle in Subfolders(System.IO.Path.Combine(nativeBottles, "bottles")))
        {
            string? runner = YamlValue(System.IO.Path.Combine(bottle, "bottle.yml"), "Runner");
            string runnerWine = runner is null ? "" : System.IO.Path.Combine(nativeBottles, "runners", runner, "bin", "wine");
            if (File.Exists(runnerWine))
                Add(new WinePrefix("Bottles: " + System.IO.Path.GetFileName(bottle), bottle, [runnerWine])
                {
                    Environment = new Dictionary<string, string> { ["WINEPREFIX"] = bottle },
                });
            else if (wine)
                Add(Plain("Bottles: " + System.IO.Path.GetFileName(bottle), bottle));
        }
        string flatpakBottles = System.IO.Path.Combine(home, ".var", "app", "com.usebottles.bottles", "data", "bottles", "bottles");
        if (onPath("flatpak"))
            foreach (string bottle in Subfolders(flatpakBottles))
            {
                string name = System.IO.Path.GetFileName(bottle);
                Add(new WinePrefix("Bottles: " + name, bottle, ["flatpak", "run", "--command=bottles-cli", "com.usebottles.bottles", "run", "-b", name, "-e"]));
            }

        // Lutris: games' YAML files give the prefix and the Wine version.
        string lutrisRunners = System.IO.Path.Combine(home, ".local", "share", "lutris", "runners", "wine");
        foreach (string gamesDir in new[] { System.IO.Path.Combine(home, ".config", "lutris", "games"), System.IO.Path.Combine(home, ".local", "share", "lutris", "games") })
            foreach (string game in Files(gamesDir, "*.yml"))
            {
                if (YamlValue(game, "prefix") is not { Length: > 0 } prefix)
                    continue;
                string? version = YamlValue(game, "version");
                string runnerWine = version is null ? "" : System.IO.Path.Combine(lutrisRunners, version, "bin", "wine");
                string name = "Lutris: " + System.IO.Path.GetFileNameWithoutExtension(game);
                if (File.Exists(runnerWine))
                    Add(new WinePrefix(name, prefix, [runnerWine]) { Environment = new Dictionary<string, string> { ["WINEPREFIX"] = prefix } });
                else if (wine)
                    Add(Plain(name, prefix));
            }

        // PlayOnLinux.
        if (wine)
            foreach (string prefix in Subfolders(System.IO.Path.Combine(home, ".PlayOnLinux", "wineprefix")))
                Add(Plain("PlayOnLinux: " + System.IO.Path.GetFileName(prefix), prefix));

        return prefixes;
    }

    private static IEnumerable<string> Subfolders(string dir)
    {
        try
        {
            return Directory.Exists(dir) ? Directory.GetDirectories(dir).Order(StringComparer.Ordinal).ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IEnumerable<string> Files(string dir, string pattern)
    {
        try
        {
            return Directory.Exists(dir) ? Directory.GetFiles(dir, pattern).Order(StringComparer.Ordinal).ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// The first "key: value" line for <paramref name="key"/> in a YAML file (enough for the
    /// flat settings Bottles and Lutris write), quotes removed.
    /// </summary>
    public static string? YamlValue(string file, string key)
    {
        if (ActionFiles.Read(file) is not { } text)
            return null;
        Match match = Regex.Match(text, @"^\s*" + Regex.Escape(key) + @":\s*(.+?)\s*$", RegexOptions.Multiline);
        return match.Success ? match.Groups[1].Value.Trim('"', '\'') : null;
    }
}
