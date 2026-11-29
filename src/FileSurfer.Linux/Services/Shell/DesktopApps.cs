using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// An application from a freedesktop.org <c>.desktop</c> file.
/// </summary>
/// <param name="Id">Desktop file ID, e.g. <c>org.gnome.TextEditor.desktop</c>.</param>
/// <param name="FilePath">Where the .desktop file is.</param>
public sealed record DesktopEntry(
    string Id,
    string FilePath,
    string Name,
    string Exec,
    string? Icon,
    IReadOnlyList<string> MimeTypes,
    bool NoDisplay,
    bool Hidden,
    bool Terminal
)
{
    /// <summary>
    /// Parses the [Desktop Entry] group of a .desktop file; <see langword="null"/> if it isn't an
    /// application with an Exec line.
    /// </summary>
    /// <param name="language">UI language (e.g. "de" or "de_AT") for localized names.</param>
    public static DesktopEntry? Parse(string id, string filePath, string text, string? language = null)
    {
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        bool inEntry = false;
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (line.StartsWith('['))
            {
                inEntry = line == "[Desktop Entry]";
                continue;
            }
            if (!inEntry || line.StartsWith('#') || line.IndexOf('=') is not (> 0 and var eq))
                continue;

            values.TryAdd(line[..eq].Trim(), UnescapeString(line[(eq + 1)..].Trim()));
        }

        if (values.GetValueOrDefault("Type") is { } type && type != "Application")
            return null;
        if (values.GetValueOrDefault("Exec") is not { Length: > 0 } exec)
            return null;

        string name = LocalizedName(values, language) ?? values.GetValueOrDefault("Name") ?? id;
        string[] mimes = (values.GetValueOrDefault("MimeType") ?? string.Empty).Split(
            ';',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );
        return new DesktopEntry(
            id,
            filePath,
            name,
            exec,
            values.GetValueOrDefault("Icon"),
            mimes,
            IsTrue(values, "NoDisplay"),
            IsTrue(values, "Hidden"),
            IsTrue(values, "Terminal")
        );
    }

    /// <summary>
    /// The spec's string escapes (\s, \n, \t, \r, \\), applied to every value before anything
    /// else; Exec's quoting rules come after, which is why a literal backslash in a quoted Exec
    /// argument is written as four backslashes.
    /// </summary>
    public static string UnescapeString(string value)
    {
        if (!value.Contains('\\'))
            return value;

        StringBuilder result = new(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\' || i + 1 >= value.Length)
            {
                result.Append(value[i]);
                continue;
            }
            char next = value[++i];
            result.Append(next switch
            {
                's' => " ",
                'n' => "\n",
                't' => "\t",
                'r' => "\r",
                '\\' => "\\",
                _ => "\\" + next, // not a string escape (e.g. \" for Exec): leave it for later
            });
        }
        return result.ToString();
    }

    private static bool IsTrue(Dictionary<string, string> values, string key) =>
        string.Equals(values.GetValueOrDefault(key), "true", StringComparison.OrdinalIgnoreCase);

    private static string? LocalizedName(Dictionary<string, string> values, string? language)
    {
        if (string.IsNullOrEmpty(language))
            return null;

        // "de_AT" tries Name[de_AT], then Name[de].
        foreach (string lang in new[] { language, language.Split('_')[0] }.Distinct())
            if (values.TryGetValue($"Name[{lang}]", out string? localized) && localized.Length > 0)
                return localized;
        return null;
    }
}

/// <summary>
/// The [Default Applications], [Added Associations] and [Removed Associations] of one
/// <c>mimeapps.list</c> file.
/// </summary>
public sealed class MimeAppsList
{
    public Dictionary<string, List<string>> Defaults { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> Added { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> Removed { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static MimeAppsList Parse(string text)
    {
        MimeAppsList list = new();
        Dictionary<string, List<string>>? section = null;
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.StartsWith('['))
            {
                section = line switch
                {
                    "[Default Applications]" => list.Defaults,
                    "[Added Associations]" => list.Added,
                    "[Removed Associations]" => list.Removed,
                    _ => null,
                };
                continue;
            }
            if (section is null || line.StartsWith('#') || line.IndexOf('=') is not (> 0 and var eq))
                continue;

            string mime = line[..eq].Trim();
            string[] ids = line[(eq + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (!section.TryGetValue(mime, out List<string>? existing))
                section[mime] = existing = new List<string>();
            existing.AddRange(ids);
        }
        return list;
    }
}

/// <summary>
/// The installed applications and file associations of the user (freedesktop.org Desktop Entry
/// and MIME Applications Associations specifications).
/// </summary>
public sealed class DesktopAppDatabase
{
    private readonly Dictionary<string, DesktopEntry> _entries;
    private readonly IReadOnlyList<MimeAppsList> _lists; // highest precedence first

    public DesktopAppDatabase(IEnumerable<DesktopEntry> entries, IReadOnlyList<MimeAppsList> listsByPrecedence)
    {
        _entries = new Dictionary<string, DesktopEntry>(StringComparer.Ordinal);
        foreach (DesktopEntry entry in entries)
            _entries.TryAdd(entry.Id, entry); // earlier directories take precedence
        _lists = listsByPrecedence;
    }

    /// <summary>
    /// Gets an application by desktop file ID.
    /// </summary>
    public DesktopEntry? Find(string id) => _entries.GetValueOrDefault(id);

    /// <summary>
    /// Gets every visible application, by name.
    /// </summary>
    public IReadOnlyList<DesktopEntry> AllApps() =>
        _entries.Values
            .Where(e => !e.NoDisplay && !e.Hidden)
            .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>
    /// Gets the default application for <paramref name="mime"/>, if any.
    /// </summary>
    public DesktopEntry? DefaultFor(string mime)
    {
        foreach (MimeAppsList list in _lists)
            if (list.Defaults.TryGetValue(mime, out List<string>? ids))
                foreach (string id in ids)
                    if (Find(id) is { Hidden: false } app)
                        return app;
        return null;
    }

    /// <summary>
    /// Gets the applications that can open <paramref name="mime"/>: the default first, then
    /// added associations, then applications declaring the type; removed associations are
    /// left out.
    /// </summary>
    public IReadOnlyList<DesktopEntry> AppsFor(string mime)
    {
        HashSet<string> removed = new(
            _lists.SelectMany(l => l.Removed.GetValueOrDefault(mime) ?? []),
            StringComparer.Ordinal
        );
        List<DesktopEntry> result = new();
        HashSet<string> seen = new(StringComparer.Ordinal);

        void Add(DesktopEntry? app)
        {
            if (app is { Hidden: false } && !removed.Contains(app.Id) && seen.Add(app.Id))
                result.Add(app);
        }

        Add(DefaultFor(mime));
        foreach (MimeAppsList list in _lists)
            foreach (string id in list.Added.GetValueOrDefault(mime) ?? [])
                Add(Find(id));
        foreach (DesktopEntry app in _entries.Values.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
            if (app.MimeTypes.Contains(mime, StringComparer.OrdinalIgnoreCase))
                Add(app);
        return result;
    }

    /// <summary>
    /// Loads the database from the standard XDG locations.
    /// </summary>
    public static DesktopAppDatabase LoadFromSystem()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string dataHome = Env("XDG_DATA_HOME") ?? Path.Combine(home, ".local", "share");
        string configHome = Env("XDG_CONFIG_HOME") ?? Path.Combine(home, ".config");
        string[] dataDirs = (Env("XDG_DATA_DIRS") ?? "/usr/local/share:/usr/share").Split(':', StringSplitOptions.RemoveEmptyEntries);
        string[] configDirs = (Env("XDG_CONFIG_DIRS") ?? "/etc/xdg").Split(':', StringSplitOptions.RemoveEmptyEntries);

        string[] appDirs = new[] { dataHome }.Concat(dataDirs).Select(d => Path.Combine(d, "applications")).ToArray();
        string? language = Env("LANG")?.Split('.')[0];

        List<DesktopEntry> entries = new();
        foreach (string dir in appDirs)
            entries.AddRange(ReadEntries(dir, language));

        // mimeapps.list precedence: user config, system config, user data, system data.
        string?[] desktops = (Env("XDG_CURRENT_DESKTOP") ?? string.Empty).ToLowerInvariant().Split(':', StringSplitOptions.RemoveEmptyEntries);
        List<string> listPaths = new();
        foreach (string dir in new[] { configHome }.Concat(configDirs).Concat(appDirs))
        {
            foreach (string? desktop in desktops)
                listPaths.Add(Path.Combine(dir, $"{desktop}-mimeapps.list"));
            listPaths.Add(Path.Combine(dir, "mimeapps.list"));
        }
        List<MimeAppsList> lists = listPaths
            .Where(File.Exists)
            .Select(p => SafeRead(p))
            .OfType<string>()
            .Select(MimeAppsList.Parse)
            .ToList();

        return new DesktopAppDatabase(entries, lists);
    }

    private static string? Env(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;

    private static string? SafeRead(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Desktop file IDs of files in subdirectories use "-": applications/kde/foo.desktop -> kde-foo.desktop
    private static IEnumerable<DesktopEntry> ReadEntries(string dir, string? language)
    {
        if (!Directory.Exists(dir))
            yield break;

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(dir, "*.desktop", SearchOption.AllDirectories).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (string file in files)
        {
            string id = Path.GetRelativePath(dir, file).Replace(Path.DirectorySeparatorChar, '-');
            if (SafeRead(file) is { } text && DesktopEntry.Parse(id, file, text, language) is { } entry)
                yield return entry;
        }
    }
}

/// <summary>
/// Expands a desktop entry's <c>Exec</c> line into an argument vector.
/// </summary>
public static class DesktopExec
{
    /// <summary>
    /// Splits the Exec value into arguments (honouring double quotes and the spec's escapes) and
    /// replaces field codes: <c>%f %F</c> the file path, <c>%u %U</c> its file URI, <c>%i</c>
    /// "--icon ICON", <c>%c</c> the name, <c>%k</c> the .desktop file, <c>%%</c> a literal "%".
    /// Deprecated codes are dropped.
    /// </summary>
    public static IReadOnlyList<string> Expand(DesktopEntry entry, string filePath)
    {
        List<string> args = new();
        foreach (string token in Tokenize(entry.Exec))
        {
            switch (token)
            {
                case "%f" or "%F":
                    args.Add(filePath);
                    continue;
                case "%u" or "%U":
                    args.Add(FileUri(filePath));
                    continue;
                case "%i":
                    if (!string.IsNullOrEmpty(entry.Icon))
                        args.AddRange(["--icon", entry.Icon]);
                    continue;
                case "%d" or "%D" or "%n" or "%N" or "%v" or "%m":
                    continue;
            }

            StringBuilder sb = new();
            for (int i = 0; i < token.Length; i++)
            {
                if (token[i] != '%' || i + 1 >= token.Length)
                {
                    sb.Append(token[i]);
                    continue;
                }
                char code = token[++i];
                switch (code)
                {
                    case '%': sb.Append('%'); break;
                    case 'f' or 'F': sb.Append(filePath); break;
                    case 'u' or 'U': sb.Append(FileUri(filePath)); break;
                    case 'c': sb.Append(entry.Name); break;
                    case 'k': sb.Append(entry.FilePath); break;
                    default: break; // unknown or deprecated: removed
                }
            }
            if (sb.Length > 0)
                args.Add(sb.ToString());
        }
        return args;
    }

    /// <summary>
    /// Builds the file:// URI of an absolute Unix path, escaping each segment
    /// ("/a b/c" -> "file:///a%20b/c"). Independent of the OS the code runs on.
    /// </summary>
    public static string FileUri(string path) =>
        "file://" + string.Join("/", path.Split('/').Select(Uri.EscapeDataString));

    /// <summary>
    /// Splits an Exec value into arguments.
    /// </summary>
    public static List<string> Tokenize(string exec)
    {
        List<string> tokens = new();
        StringBuilder current = new();
        bool inQuotes = false;
        bool hasToken = false;
        for (int i = 0; i < exec.Length; i++)
        {
            char c = exec[i];
            if (inQuotes)
            {
                if (c == '\\' && i + 1 < exec.Length && exec[i + 1] is '"' or '`' or '$' or '\\')
                    current.Append(exec[++i]);
                else if (c == '"')
                    inQuotes = false;
                else
                    current.Append(c);
            }
            else if (c == '"')
            {
                inQuotes = true;
                hasToken = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (hasToken || current.Length > 0)
                    tokens.Add(current.ToString());
                current.Clear();
                hasToken = false;
            }
            else
            {
                current.Append(c);
            }
        }
        if (hasToken || current.Length > 0)
            tokens.Add(current.ToString());
        return tokens;
    }
}
