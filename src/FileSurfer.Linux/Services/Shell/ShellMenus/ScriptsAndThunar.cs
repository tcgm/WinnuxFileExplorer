using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell.ShellMenus;

/// <summary>
/// The scripts folders of Nautilus, Nemo and Caja: every executable file there (subfolders as
/// submenus) under one "Scripts" submenu. Each script runs in the open folder with the selected
/// items' names as arguments and the file manager's variables
/// (<c>NAUTILUS_SCRIPT_SELECTED_FILE_PATHS</c>...) set, as that file manager would.
/// </summary>
public sealed class ScriptFolders(IReadOnlyList<(string Dir, string Prefix)> folders) : IActionSource
{
    public static ScriptFolders ForCurrentUser()
    {
        string data = XdgDirs.Data()[0].Dir;
        string config = Path.Combine(XdgDirs.Home, ".config");
        return new([
            (Path.Combine(data, "nautilus", "scripts"), "NAUTILUS_SCRIPT_"),
            (Path.Combine(data, "nemo", "scripts"), "NEMO_SCRIPT_"),
            (Path.Combine(config, "caja", "scripts"), "CAJA_SCRIPT_"),
        ]);
    }

    public IReadOnlyList<ShellMenuItem> Items(ActionContext context)
    {
        List<ShellMenuItem> scripts = folders.SelectMany(f => Folder(f.Dir, f.Prefix, context, depth: 0)).ToList();
        return ShellMenuItem.Submenu("Scripts", "text-x-script", scripts) is { } menu ? [menu] : [];
    }

    private static IEnumerable<ShellMenuItem> Folder(string dir, string prefix, ActionContext context, int depth)
    {
        if (depth > 4 || !Directory.Exists(dir))
            yield break;
        IEnumerable<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(dir).Where(e => !Path.GetFileName(e).StartsWith('.')).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }
        foreach (string entry in entries)
        {
            string name = Path.GetFileName(entry);
            if (Directory.Exists(entry))
            {
                if (ShellMenuItem.Submenu(name, "folder", Folder(entry, prefix, context, depth + 1).ToList()) is { } sub)
                    yield return sub;
            }
            else if (ActionFiles.IsExecutable(entry))
            {
                string script = entry;
                yield return ShellMenuItem.Command(name, null, () => Run(script, prefix, context));
            }
        }
    }

    /// <summary>
    /// Runs a script the way Nautilus does: arguments are the selected items' names, the working
    /// folder the open one, and the selection in <c>{prefix}SELECTED_FILE_PATHS</c> /
    /// <c>SELECTED_URIS</c> (one per line) with the folder in <c>CURRENT_URI</c>.
    /// </summary>
    public static IResult Run(string script, string prefix, ActionContext context)
    {
        IReadOnlyList<ActionTarget> selected = context.Request.IsBackground ? [] : context.Targets;
        Dictionary<string, string> environment = new()
        {
            [prefix + "SELECTED_FILE_PATHS"] = string.Concat(selected.Select(t => t.Path + "\n")),
            [prefix + "SELECTED_URIS"] = string.Concat(selected.Select(t => ActionRunner.Uri(t.Path) + "\n")),
            [prefix + "CURRENT_URI"] = ActionRunner.Uri(context.Request.Folder),
        };
        return ActionRunner.Start([script, .. selected.Select(t => t.Name)], context.Request.Folder, environment: environment);
    }
}

/// <summary>
/// Thunar's custom actions (<c>~/.config/Thunar/uca.xml</c>): each with the kinds of items it
/// applies to (folders, audio, image, text, video, other files), name patterns, an allowed
/// number of items (<c>range</c>), and a shell command with <c>%f %F %u %U %d %D %n %N</c>.
/// Folder actions also show on the folder background, for the open folder.
/// </summary>
public sealed class ThunarActions(string file) : IActionSource
{
    public static ThunarActions ForCurrentUser() => new(Path.Combine(KnownFolders.ConfigHome, "Thunar", "uca.xml"));

    public IReadOnlyList<ShellMenuItem> Items(ActionContext context)
    {
        if (ActionFiles.Read(file) is not { } text)
            return [];
        try
        {
            return FromXml(XDocument.Parse(text), context);
        }
        catch (System.Xml.XmlException)
        {
            return [];
        }
    }

    public static IReadOnlyList<ShellMenuItem> FromXml(XDocument document, ActionContext context)
    {
        List<ShellMenuItem> items = new();
        Dictionary<string, List<ShellMenuItem>> submenus = new(StringComparer.Ordinal);
        foreach (XElement action in document.Root?.Elements("action") ?? [])
        {
            string? name = action.Element("name")?.Value.Trim();
            string? command = action.Element("command")?.Value.Trim();
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(command) || !Applies(action, context))
                continue;
            string? icon = action.Element("icon")?.Value.Trim() is { Length: > 0 } i ? i : null;
            IReadOnlyList<ActionTarget> targets = context.Targets;
            string folder = context.Request.Folder;
            ShellMenuItem item = ShellMenuItem.Command(name, icon, () => ActionRunner.StartShell(Expand(command, targets), folder));
            if (action.Element("submenu")?.Value.Trim() is { Length: > 0 } submenu)
            {
                if (!submenus.TryGetValue(submenu, out List<ShellMenuItem>? list))
                {
                    submenus[submenu] = list = new();
                    items.Add(new ShellMenuItem(submenu, null, null, list));
                }
                list.Add(item);
            }
            else
                items.Add(item);
        }
        return items;
    }

    private static bool Applies(XElement action, ActionContext context)
    {
        if (action.Element("range")?.Value.Trim() is { Length: > 0 } range && !InRange(range, context.Targets.Count))
            return false;
        string[] patterns = (action.Element("patterns")?.Value ?? "*").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return context.Targets.All(t => KindAllowed(action, t) && patterns.Any(p => Glob(p, t.Name)));
    }

    private static bool KindAllowed(XElement action, ActionTarget target)
    {
        if (target.IsDirectory)
            return action.Element("directories") is not null;
        string kind = target.Mime.Split('/')[0] switch
        {
            "audio" => "audio-files",
            "image" => "image-files",
            "video" => "video-files",
            "text" => "text-files",
            _ => "other-files",
        };
        return action.Element(kind) is not null;
    }

    // "1", "2-*", "1-3"; "*" for any number.
    private static bool InRange(string range, int count)
    {
        string[] parts = range.Split('-', 2);
        int Bound(string s, int infinite) => s.Trim() == "*" ? infinite : int.TryParse(s, out int n) ? n : infinite;
        int min = Bound(parts[0], 0);
        int max = parts.Length == 2 ? Bound(parts[1], int.MaxValue) : min;
        return count >= min && count <= max;
    }

    private static bool Glob(string pattern, string value) =>
        Regex.IsMatch(value, "^" + Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$", RegexOptions.IgnoreCase);

    /// <summary>
    /// Puts the items into the command line, each shell-quoted.
    /// </summary>
    public static string Expand(string command, IReadOnlyList<ActionTarget> targets)
    {
        ActionTarget? first = targets.FirstOrDefault();
        string Quoted(IEnumerable<string?> values) => string.Join(' ', values.Select(v => ActionRunner.ShellQuote(v ?? "")));
        StringBuilder sb = new();
        for (int i = 0; i < command.Length; i++)
        {
            if (command[i] != '%' || i + 1 >= command.Length)
            {
                sb.Append(command[i]);
                continue;
            }
            sb.Append(command[++i] switch
            {
                'f' => Quoted([first?.Path]),
                'F' => Quoted(targets.Select(t => t.Path)),
                'u' => Quoted([first is null ? "" : ActionRunner.Uri(first.Path)]),
                'U' => Quoted(targets.Select(t => ActionRunner.Uri(t.Path))),
                'd' => Quoted([first?.Parent]),
                'D' => Quoted(targets.Select(t => t.Parent)),
                'n' => Quoted([first?.Name]),
                'N' => Quoted(targets.Select(t => t.Name)),
                '%' => "%",
                char other => "%" + other,
            });
        }
        return sb.ToString();
    }
}
