using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell.ShellMenus;

/// <summary>
/// FileManager-Actions (the freedesktop.org "Desktop Entry for Menu Actions" format used by Caja
/// and Nautilus-Actions): <c>.desktop</c> files of <c>Type=Action</c> in
/// <c>file-manager/actions</c>, each with profiles holding the conditions (<c>MimeTypes</c>,
/// <c>Basenames</c>, <c>SelectionCount</c>, <c>Folders</c>) and the command. The first profile
/// whose conditions hold is used.
/// </summary>
public sealed class FileManagerActions(IReadOnlyList<string> dirs, IReadOnlyList<string> languages) : IActionSource
{
    private const string Entry = "Desktop Entry";

    public static FileManagerActions ForCurrentUser(IReadOnlyList<string> languages) =>
        new(XdgDirs.Data().Select(d => Path.Combine(d.Dir, "file-manager", "actions")).ToList(), languages);

    public IReadOnlyList<ShellMenuItem> Items(ActionContext context)
    {
        List<ShellMenuItem> items = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string dir in dirs)
            foreach (string file in ActionFiles.List(dir, "*.desktop", recursive: true))
                if (seen.Add(Path.GetFileName(file)) && ActionFiles.Read(file) is { } text && FromFile(KeyFile.Parse(text), context) is { } item)
                    items.Add(item);
        return items;
    }

    /// <summary>
    /// The entry one action file gives for the context, or null.
    /// </summary>
    public ShellMenuItem? FromFile(KeyFile file, ActionContext context)
    {
        if (!file.HasGroup(Entry) || (file.Get(Entry, "Type") ?? "Action") != "Action")
            return null;
        if (!file.GetBool(Entry, "Enabled", true) || file.GetBool(Entry, "Hidden", false))
            return null;
        bool wanted = context.Request.IsBackground ? file.GetBool(Entry, "TargetLocation", false) : file.GetBool(Entry, "TargetContext", true);
        if (!wanted || !ShownHere(file, Entry))
            return null;

        foreach (string profileId in file.GetList(Entry, "Profiles"))
        {
            string profile = "X-Action-Profile " + profileId;
            if (!file.HasGroup(profile) || file.Get(profile, "Exec") is not { Length: > 0 } exec)
                continue;
            if (!ShownHere(file, profile) || !Matches(file, profile, context) || !ActionRunner.CanRun(exec))
                continue;

            string name = file.Get(Entry, "Name", languages) ?? profileId;
            string? icon = file.Get(Entry, "Icon");
            bool terminal = file.Get(profile, "ExecutionMode") == "Terminal";
            string folder = file.Get(profile, "Path") is { Length: > 0 } workDir ? workDir : context.Request.Folder;
            IReadOnlyList<ActionTarget> targets = context.Targets;
            return ShellMenuItem.Command(name, icon, () => Run(exec, targets, folder, terminal));
        }
        return null;
    }

    // OnlyShowIn / NotShowIn (desktop names) and TryExec, at the action or the profile.
    private static bool ShownHere(KeyFile file, string group)
    {
        if (file.Get(group, "TryExec") is { Length: > 0 } tryExec && !ActionRunner.OnPath(tryExec))
            return false;
        string[] desktops = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries);
        if (file.GetList(group, "OnlyShowIn") is { Count: > 0 } only && !only.Any(d => desktops.Contains(d, StringComparer.OrdinalIgnoreCase)))
            return false;
        return !file.GetList(group, "NotShowIn").Any(d => desktops.Contains(d, StringComparer.OrdinalIgnoreCase));
    }

    private static bool Matches(KeyFile file, string profile, ActionContext context)
    {
        IReadOnlyList<string> mimes = file.GetList(profile, "MimeTypes");
        if (mimes.Count > 0 && !context.AllMatch(mimes))
            return false;
        if (file.GetList(profile, "Schemes") is { Count: > 0 } schemes && !schemes.Contains("file"))
            return false;
        if (file.Get(profile, "SelectionCount") is { Length: > 0 } count && !CountMatches(count, context.Targets.Count))
            return false;

        bool matchCase = file.GetBool(profile, "Matchcase", true);
        IReadOnlyList<string> names = file.GetList(profile, "Basenames");
        if (names.Count > 0 && !context.Targets.All(t => GlobList(names, t.Name, matchCase)))
            return false;
        IReadOnlyList<string> folders = file.GetList(profile, "Folders");
        if (folders.Count > 0 && !context.Targets.All(t => GlobList(folders.Select(f => f.EndsWith('*') ? f : f.TrimEnd('/') + "/*").ToList(), t.Parent.TrimEnd('/') + "/", true)))
            return false;
        return true;
    }

    /// <summary>
    /// "&gt;0", "=1", "&lt;3" (a bare number means "=").
    /// </summary>
    public static bool CountMatches(string condition, int count)
    {
        condition = condition.Trim();
        char op = condition[0] is '<' or '>' or '=' ? condition[0] : '=';
        string number = condition[0] is '<' or '>' or '=' ? condition[1..] : condition;
        if (!int.TryParse(number.Trim(), out int n))
            return true;
        return op switch { '<' => count < n, '>' => count > n, _ => count == n };
    }

    // Patterns with * and ?, a leading "!" excluding.
    private static bool GlobList(IReadOnlyList<string> patterns, string value, bool matchCase)
    {
        List<string> include = patterns.Where(p => !p.StartsWith('!')).ToList();
        IEnumerable<string> exclude = patterns.Where(p => p.StartsWith('!')).Select(p => p[1..]);
        return (include.Count == 0 || include.Any(p => Glob(p, value, matchCase))) && !exclude.Any(p => Glob(p, value, matchCase));
    }

    private static bool Glob(string pattern, string value, bool matchCase) =>
        Regex.IsMatch(
            value,
            "^" + Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$",
            matchCase ? RegexOptions.None : RegexOptions.IgnoreCase
        );

    /// <summary>
    /// Runs the profile's command. Codes: <c>%f %F</c> path(s), <c>%u %U</c> URI(s), <c>%d %D</c>
    /// folder(s) holding them, <c>%b %B</c> name(s), <c>%w %W</c> name(s) without extension,
    /// <c>%x %X</c> extension(s), <c>%m %M</c> MIME type(s), <c>%c</c> count, <c>%s</c> scheme,
    /// <c>%h %n %p</c> host, user, port, <c>%o %O</c> nothing, <c>%%</c> "%". A command whose
    /// first code is a singular one runs once per item.
    /// </summary>
    public static IResult Run(string exec, IReadOnlyList<ActionTarget> targets, string folder, bool terminal)
    {
        foreach (IReadOnlyList<ActionTarget> run in Runs(exec, targets))
        {
            IResult result = ActionRunner.Start(Argv(exec, run), folder, terminal);
            if (!result.IsOk)
                return result;
        }
        return SimpleResult.Ok();
    }

    private static IEnumerable<IReadOnlyList<ActionTarget>> Runs(string exec, IReadOnlyList<ActionTarget> targets)
    {
        for (int i = 0; i + 1 < exec.Length; i++)
        {
            if (exec[i] != '%')
                continue;
            char code = exec[++i];
            if (code is 'b' or 'd' or 'f' or 'm' or 'u' or 'w' or 'x')
                return targets.Select(t => (IReadOnlyList<ActionTarget>)[t]);
            if (code is 'B' or 'D' or 'F' or 'M' or 'U' or 'W' or 'X')
                break;
        }
        return [targets];
    }

    /// <summary>
    /// The argument vector for one run.
    /// </summary>
    public static IReadOnlyList<string> Argv(string exec, IReadOnlyList<ActionTarget> targets)
    {
        ActionTarget? first = targets.FirstOrDefault();
        string? One(char code, ActionTarget? t) => t is null ? null : code switch
        {
            'f' or 'F' => t.Path,
            'u' or 'U' => ActionRunner.Uri(t.Path),
            'd' or 'D' => t.Parent,
            'b' or 'B' => t.Name,
            'w' or 'W' => Path.GetFileNameWithoutExtension(t.Name),
            'x' or 'X' => t.Extension,
            'm' or 'M' => t.Mime,
            _ => null,
        };

        List<string> argv = new();
        foreach (string token in DesktopExec.Tokenize(exec))
        {
            if (token.Length == 2 && token[0] == '%' && "BDFMUWX".Contains(token[1]))
            {
                argv.AddRange(targets.Select(t => One(token[1], t) ?? ""));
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
                sb.Append(code switch
                {
                    '%' => "%",
                    'c' => targets.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    's' => "file",
                    'h' or 'p' or 'o' or 'O' => "",
                    'n' => Environment.UserName,
                    >= 'A' and <= 'Z' => string.Join(' ', targets.Select(t => One(code, t))),
                    _ => One(code, first) ?? "",
                });
            }
            if (sb.Length > 0)
                argv.Add(sb.ToString());
        }
        return argv;
    }
}
