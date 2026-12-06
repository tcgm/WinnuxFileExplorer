using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using FileSurfer.Core;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Linux.Models.FileInformation;

namespace FileSurfer.Linux.Services.Shell.ShellMenus;

/// <summary>
/// A key file (<c>.desktop</c>, <c>.nemo_action</c>...): groups of <c>key=value</c> lines, with
/// translations as <c>key[lang]=value</c>.
/// </summary>
public sealed class KeyFile
{
    private readonly Dictionary<string, Dictionary<string, string>> _groups = new(StringComparer.Ordinal);

    public static KeyFile Parse(string text)
    {
        KeyFile file = new();
        Dictionary<string, string>? group = null;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r').Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                string name = line[1..^1];
                if (!file._groups.TryGetValue(name, out group))
                    file._groups[name] = group = new(StringComparer.Ordinal);
                continue;
            }
            int eq = line.IndexOf('=');
            if (group is not null && eq > 0)
                group.TryAdd(line[..eq].Trim(), DesktopEntry.UnescapeString(line[(eq + 1)..].Trim()));
        }
        return file;
    }

    public bool HasGroup(string group) => _groups.ContainsKey(group);

    public IEnumerable<string> Groups => _groups.Keys;

    /// <summary>
    /// A value, translated when a translation for one of <paramref name="languages"/> exists.
    /// </summary>
    public string? Get(string group, string key, IReadOnlyList<string>? languages = null)
    {
        if (!_groups.TryGetValue(group, out Dictionary<string, string>? values))
            return null;
        foreach (string language in languages ?? [])
            if (values.TryGetValue($"{key}[{language}]", out string? translated) && translated.Length > 0)
                return translated;
        return values.TryGetValue(key, out string? value) ? value : null;
    }

    public bool GetBool(string group, string key, bool fallback) =>
        Get(group, key) is { } value ? value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1" : fallback;

    /// <summary>
    /// A <c>;</c>-separated list (an empty last element dropped).
    /// </summary>
    public IReadOnlyList<string> GetList(string group, string key) =>
        Get(group, key) is { } value ? SplitList(value) : [];

    public static IReadOnlyList<string> SplitList(string value) =>
        value.Split(';').Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
}

/// <summary>
/// File types for matching actions: an item's MIME type and the types it is a kind of
/// (shared-mime-info's <c>subclasses</c>, so a C# file is also <c>text/plain</c>), and the
/// patterns file managers use (<c>image/*</c>, <c>*/*</c>, KDE's <c>all/allfiles</c>...).
/// </summary>
public sealed class MimeResolver(
    IReadOnlyDictionary<string, string> extToMime,
    Func<string, string?> sniff,
    IReadOnlyDictionary<string, IReadOnlyList<string>> parents,
    IReadOnlyDictionary<string, string> aliases
)
{
    public const string Directory = "inode/directory";
    public const string Unknown = "application/octet-stream";

    /// <summary>
    /// Loads the subclass and alias tables of the installed MIME database; the glob table is
    /// the one the icon provider already read.
    /// </summary>
    public static MimeResolver Load(IReadOnlyDictionary<string, string> extToMime, Func<string, string?> sniff)
    {
        Dictionary<string, IReadOnlyList<string>> parents = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> aliases = new(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in MimeDirs())
        {
            foreach ((string child, string parent) in Pairs(Path.Combine(dir, "subclasses")))
                parents[child] = parents.TryGetValue(child, out IReadOnlyList<string>? known) ? [.. known, parent] : [parent];
            foreach ((string alias, string mime) in Pairs(Path.Combine(dir, "aliases")))
                aliases.TryAdd(alias, mime);
        }
        return new MimeResolver(extToMime, sniff, parents, aliases);
    }

    private static IEnumerable<string> MimeDirs()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
        string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d ? d : Path.Combine(home, ".local", "share");
        string dataDirs = Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } dd ? dd : "/usr/local/share:/usr/share";
        return new[] { dataHome }.Concat(dataDirs.Split(':', StringSplitOptions.RemoveEmptyEntries)).Select(x => Path.Combine(x, "mime"));
    }

    private static IEnumerable<(string, string)> Pairs(string file)
    {
        string[] lines;
        try
        {
            if (!File.Exists(file))
                yield break;
            lines = File.ReadAllLines(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }
        foreach (string line in lines)
            if (line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [{ } a, { } b])
                yield return (a, b);
    }

    /// <summary>
    /// The item's MIME type ("text/x-csharp"); directories are <c>inode/directory</c>.
    /// </summary>
    public string MimeOf(string path, bool isDirectory)
    {
        if (isDirectory)
            return Directory;
        foreach (string ext in LocalPathTools.EnumerateExtensions(path))
            if (extToMime.TryGetValue(ext, out string? mime) || extToMime.TryGetValue(ext.ToLowerInvariant(), out mime))
                return Canonical(Thumbnailers.ToMimeType(mime));
        return sniff(path) is { Length: > 0 } sniffed ? Canonical(Thumbnailers.ToMimeType(sniffed)) : Unknown;
    }

    private string Canonical(string mime) => aliases.TryGetValue(mime, out string? real) ? real : mime;

    /// <summary>
    /// The type and every type it is a kind of: subclasses, then <c>text/plain</c> for text and
    /// <c>application/octet-stream</c> for any file, as the spec says.
    /// </summary>
    public IReadOnlyList<string> Ancestry(string mime)
    {
        List<string> result = [mime];
        for (int i = 0; i < result.Count; i++)
            foreach (string parent in parents.GetValueOrDefault(result[i]) ?? [])
                if (!result.Contains(parent, StringComparer.OrdinalIgnoreCase))
                    result.Add(parent);
        if (mime != Directory)
        {
            if (mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase) && !result.Contains("text/plain", StringComparer.OrdinalIgnoreCase))
                result.Add("text/plain");
            if (!result.Contains(Unknown, StringComparer.OrdinalIgnoreCase))
                result.Add(Unknown);
        }
        return result;
    }

    /// <summary>
    /// Whether an item of type <paramref name="mime"/> matches <paramref name="pattern"/>:
    /// exact (or a parent type), <c>type/*</c>, <c>*</c> / <c>*/*</c> / <c>all/all</c> (anything),
    /// <c>all/allfiles</c> (any file, not folders).
    /// </summary>
    public bool Matches(string mime, string pattern)
    {
        pattern = pattern.Trim();
        if (pattern is "*" or "*/*" or "all/all")
            return true;
        if (pattern == "all/allfiles")
            return mime != Directory;
        // KDE and file-manager-actions write folders as inode/directory; some as x-directory/normal.
        if (pattern.Equals("x-directory/normal", StringComparison.OrdinalIgnoreCase))
            pattern = Directory;
        IReadOnlyList<string> ancestry = Ancestry(mime);
        if (pattern.EndsWith("/*", StringComparison.Ordinal))
        {
            string media = pattern[..^1];
            return ancestry.Any(m => m.StartsWith(media, StringComparison.OrdinalIgnoreCase));
        }
        return ancestry.Contains(Canonical(pattern), StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>
/// One right-click request, with each item's type worked out once for every action source.
/// </summary>
public sealed class ActionContext
{
    public ActionContext(ShellMenuRequest request, MimeResolver mimes)
    {
        Request = request;
        Mimes = mimes;
        // The folder background acts on the folder itself, as Dolphin and Nemo do.
        Targets = (request.IsBackground ? [request.Folder] : request.Paths)
            .Select(p => new ActionTarget(p, System.IO.Directory.Exists(p), mimes))
            .ToList();
    }

    public ShellMenuRequest Request { get; }

    public MimeResolver Mimes { get; }

    /// <summary>
    /// The selected items, or the open folder for the background.
    /// </summary>
    public IReadOnlyList<ActionTarget> Targets { get; }

    public IReadOnlyList<string> Paths => Targets.Select(t => t.Path).ToList();

    /// <summary>
    /// Every target matches at least one of <paramref name="patterns"/> (a leading <c>!</c>
    /// excludes); with no patterns, everything matches.
    /// </summary>
    public bool AllMatch(IReadOnlyList<string> patterns)
    {
        List<string> include = patterns.Where(p => !p.StartsWith('!')).ToList();
        List<string> exclude = patterns.Where(p => p.StartsWith('!')).Select(p => p[1..]).ToList();
        return Targets.All(t =>
            (include.Count == 0 || include.Any(p => Mimes.Matches(t.Mime, p)))
            && !exclude.Any(p => Mimes.Matches(t.Mime, p)));
    }
}

/// <summary>
/// A selected item (or the open folder).
/// </summary>
public sealed class ActionTarget(string path, bool isDirectory, MimeResolver mimes)
{
    private string? _mime;

    public string Path { get; } = path;

    public bool IsDirectory { get; } = isDirectory;

    public string Mime => _mime ??= mimes.MimeOf(Path, IsDirectory);

    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('/')) is { Length: > 0 } name ? name : Path;

    public string Parent => System.IO.Path.GetDirectoryName(Path.TrimEnd('/')) ?? "/";

    /// <summary>
    /// The extension without its dot, lower case ("" for none and for folders).
    /// </summary>
    public string Extension => IsDirectory ? "" : System.IO.Path.GetExtension(Path).TrimStart('.').ToLowerInvariant();
}

/// <summary>
/// Starts an action's command: directly, through <c>sh -c</c>, or in a terminal.
/// </summary>
public static class ActionRunner
{
    /// <summary>
    /// Runs <paramref name="argv"/> in <paramref name="workingDirectory"/>, without waiting.
    /// </summary>
    public static IResult Start(IReadOnlyList<string> argv, string workingDirectory, bool terminal = false, IReadOnlyDictionary<string, string>? environment = null)
    {
        if (argv.Count == 0)
            return SimpleResult.Error("The action has no command.");
        IReadOnlyList<string> command = terminal ? InTerminal(argv) : argv;
        try
        {
            ProcessStartInfo psi = new(command[0])
            {
                UseShellExecute = false,
                WorkingDirectory = System.IO.Directory.Exists(workingDirectory) ? workingDirectory : "/",
            };
            foreach (string arg in command.Skip(1))
                psi.ArgumentList.Add(arg);
            foreach ((string key, string value) in environment ?? new Dictionary<string, string>())
                psi.Environment[key] = value;
            using Process? process = Process.Start(psi);
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error($"\"{command[0]}\" couldn't be started: {ex.Message}");
        }
    }

    /// <summary>
    /// Runs a shell command line (with the values already quoted into it).
    /// </summary>
    public static IResult StartShell(string commandLine, string workingDirectory, bool terminal = false) =>
        Start(["/bin/sh", "-c", commandLine], workingDirectory, terminal);

    /// <summary>
    /// Single-quotes a value for <c>sh</c>.
    /// </summary>
    public static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    // The user's terminal (Options), with the option that runs a command after it.
    private static IReadOnlyList<string> InTerminal(IReadOnlyList<string> argv)
    {
        if (OnPath("xdg-terminal-exec"))
            return ["xdg-terminal-exec", .. argv];
        string terminal = string.IsNullOrWhiteSpace(FileSurferSettings.Terminal) ? "xterm" : FileSurferSettings.Terminal;
        string name = System.IO.Path.GetFileName(terminal);
        string[] runOption = name switch
        {
            "gnome-terminal" or "ptyxis" or "kgx" or "mate-terminal" => ["--"],
            "kitty" or "foot" => [],
            "wezterm" => ["start", "--"],
            "xfce4-terminal" => ["-x"],
            _ => ["-e"],
        };
        return [terminal, .. runOption, .. argv];
    }

    /// <summary>
    /// Whether a program is on PATH (or, for a path, exists and can be run).
    /// </summary>
    public static bool OnPath(string program)
    {
        if (program.Contains('/'))
            return File.Exists(program);
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':', StringSplitOptions.RemoveEmptyEntries))
            if (File.Exists(System.IO.Path.Combine(dir, program)))
                return true;
        return false;
    }

    /// <summary>
    /// The file's URI ("file:///a%20b").
    /// </summary>
    public static string Uri(string path) => DesktopExec.FileUri(path);

    /// <summary>
    /// Desktop-entry style argument expansion of one token, for <c>%f %F %u %U %d %D %n %N %c %k %i %%</c>:
    /// list codes standing alone become one argument per item.
    /// </summary>
    public static IEnumerable<string> ExpandToken(string token, IReadOnlyList<ActionTarget> targets, string? name, string? icon, string? file)
    {
        switch (token)
        {
            case "%F":
                foreach (ActionTarget t in targets)
                    yield return t.Path;
                yield break;
            case "%U":
                foreach (ActionTarget t in targets)
                    yield return Uri(t.Path);
                yield break;
            case "%D":
                foreach (ActionTarget t in targets)
                    yield return t.Parent;
                yield break;
            case "%N":
                foreach (ActionTarget t in targets)
                    yield return t.Name;
                yield break;
            case "%i":
                if (!string.IsNullOrEmpty(icon))
                {
                    yield return "--icon";
                    yield return icon;
                }
                yield break;
        }

        ActionTarget? first = targets.FirstOrDefault();
        StringBuilder sb = new();
        for (int i = 0; i < token.Length; i++)
        {
            if (token[i] != '%' || i + 1 >= token.Length)
            {
                sb.Append(token[i]);
                continue;
            }
            switch (token[++i])
            {
                case '%': sb.Append('%'); break;
                case 'f' or 'F': sb.Append(first?.Path); break;
                case 'u' or 'U': sb.Append(first is null ? "" : Uri(first.Path)); break;
                case 'd' or 'D': sb.Append(first?.Parent); break;
                case 'n' or 'N': sb.Append(first?.Name); break;
                case 'c': sb.Append(name); break;
                case 'k': sb.Append(file); break;
                default: break; // deprecated or unknown: dropped
            }
        }
        if (sb.Length > 0)
            yield return sb.ToString();
    }

    /// <summary>
    /// Whether an Exec line takes one item at a time (only <c>%f %u %d %n</c>), so it is run once
    /// per selected item, as the Desktop Entry spec says.
    /// </summary>
    public static bool TakesOneItem(string exec)
    {
        bool single = false;
        for (int i = 0; i + 1 < exec.Length; i++)
        {
            if (exec[i] != '%')
                continue;
            char code = exec[++i];
            if (code is 'F' or 'U' or 'D' or 'N')
                return false;
            if (code is 'f' or 'u' or 'd' or 'n')
                single = true;
        }
        return single;
    }

    /// <summary>
    /// Runs a desktop-entry style Exec line for the targets: once with every item, or once per
    /// item when it takes one at a time.
    /// </summary>
    public static IResult RunExec(string exec, IReadOnlyList<ActionTarget> targets, string workingDirectory, bool terminal, string? name, string? icon, string? file)
    {
        List<string> tokens = DesktopExec.Tokenize(exec);
        IEnumerable<IReadOnlyList<ActionTarget>> runs = TakesOneItem(exec) && targets.Count > 1
            ? targets.Select(t => (IReadOnlyList<ActionTarget>)[t])
            : [targets];
        foreach (IReadOnlyList<ActionTarget> run in runs)
        {
            List<string> argv = tokens.SelectMany(t => ExpandToken(t, run, name, icon, file)).ToList();
            IResult result = Start(argv, workingDirectory, terminal);
            if (!result.IsOk)
                return result;
        }
        return SimpleResult.Ok();
    }

    /// <summary>
    /// Whether the Exec line's program can be found.
    /// </summary>
    public static bool CanRun(string exec) =>
        DesktopExec.Tokenize(exec).FirstOrDefault() is { Length: > 0 } program && (program is "sh" or "bash" || OnPath(program));
}
