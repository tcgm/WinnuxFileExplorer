using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileSurfer.Core.Models;

namespace FileSurfer.Core.Services.Shell;

/// <summary>
/// <c>HKEY_CLASSES_ROOT</c>: string values and subkeys (key and value names case-insensitive).
/// </summary>
public interface IClassesRegistry
{
    /// <summary>
    /// A string value ("" for the default value); null when absent.
    /// </summary>
    public string? Value(string key, string name = "");

    /// <summary>
    /// The subkeys' names.
    /// </summary>
    public IReadOnlyList<string> Subkeys(string key);

    /// <summary>
    /// The text of a resource reference ("@VSLauncherUI.dll,-1002"); null when it can't be read
    /// here.
    /// </summary>
    public string? ResolveText(string reference) => null;
}

/// <summary>
/// An item a verb applies to.
/// </summary>
public sealed record VerbTarget(string Path, bool IsDirectory)
{
    /// <summary>
    /// ".txt" (lower case), or "" for folders and files without one.
    /// </summary>
    public string Extension => IsDirectory ? "" : System.IO.Path.GetExtension(Path).ToLowerInvariant();

    public string Parent => System.IO.Path.GetDirectoryName(Path.TrimEnd('/', '\\')) ?? Path;
}

/// <summary>
/// Static verbs, the right-click entries programs register under <c>HKEY_CLASSES_ROOT</c>
/// (<c>*\shell\VSCode</c> = "Open w&amp;ith Code" with its <c>command</c>), looked up the way
/// Explorer does. Used for the Windows build and for Windows programs in Wine.
/// </summary>
public static class ShellVerbs
{
    // Verbs Explorer itself (and Winnux's menu) already covers.
    private static readonly HashSet<string> StandardVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "opennew", "openas", "edit", "print", "printto", "explore", "find", "runas", "runasuser",
        "properties", "play", "preview", "cmd", "powershell", "openinnewwindow", "opennewwindow", "opennewprocess",
        "opennewtab", "pintohome", "pintohomefile", "pintostartscreen", "taskbarpin",
    };

    /// <summary>
    /// The class keys whose verbs apply, in Explorer's order: for files the extension's ProgID,
    /// <c>SystemFileAssociations\.ext</c> and the perceived type, the extension itself, then
    /// <c>*</c> and <c>AllFilesystemObjects</c>; for folders <c>Directory</c>, <c>Folder</c>,
    /// <c>AllFilesystemObjects</c>; for the background <c>Directory\Background</c>. With several
    /// items, only classes every item has.
    /// </summary>
    public static IReadOnlyList<string> ClassKeys(IClassesRegistry registry, bool background, IReadOnlyList<VerbTarget> targets)
    {
        if (background)
            return [@"Directory\Background"];
        IEnumerable<string>? common = null;
        foreach (VerbTarget target in targets)
        {
            List<string> keys = new();
            if (target.IsDirectory)
                keys.AddRange(["Directory", "Folder", "AllFilesystemObjects"]);
            else
            {
                string ext = target.Extension;
                if (ext.Length > 0)
                {
                    if (registry.Value(ext) is { Length: > 0 } progId)
                        keys.Add(progId);
                    keys.Add(@"SystemFileAssociations\" + ext);
                    if (registry.Value(ext, "PerceivedType") is { Length: > 0 } perceived)
                        keys.Add(@"SystemFileAssociations\" + perceived);
                    keys.Add(ext);
                }
                keys.AddRange(["*", "AllFilesystemObjects"]);
            }
            common = common is null ? keys : common.Intersect(keys, StringComparer.OrdinalIgnoreCase).ToList();
        }
        return (common ?? []).ToList();
    }

    /// <summary>
    /// The verbs' entries for the request.
    /// </summary>
    /// <param name="run">Runs a verb's command line (as registered) for the targets.</param>
    public static IReadOnlyList<ShellMenuItem> Items(
        IClassesRegistry registry,
        ShellMenuRequest request,
        IReadOnlyList<VerbTarget> targets,
        Func<string, IReadOnlyList<VerbTarget>, IResult> run,
        ShellMenuOrigin origin,
        string? icon
    )
    {
        List<ShellMenuItem> items = new();
        HashSet<string> verbs = new(StringComparer.OrdinalIgnoreCase);
        foreach (string classKey in ClassKeys(registry, request.IsBackground, targets))
            foreach (string verb in registry.Subkeys(classKey + @"\shell"))
                if (!StandardVerbs.Contains(verb) && verbs.Add(verb)
                    && Verb(registry, classKey + @"\shell\" + verb, request, targets, run, icon, 0) is { } item)
                    items.Add(item with { Origin = origin });
        return items;
    }

    private static ShellMenuItem? Verb(
        IClassesRegistry registry,
        string key,
        ShellMenuRequest request,
        IReadOnlyList<VerbTarget> targets,
        Func<string, IReadOnlyList<VerbTarget>, IResult> run,
        string? icon,
        int depth
    )
    {
        if (registry.Value(key, "LegacyDisable") is not null || registry.Value(key, "ProgrammaticAccessOnly") is not null)
            return null;
        if (registry.Value(key, "Extended") is not null && !request.Extended)
            return null;
        // AppliesTo is an Advanced Query Syntax condition, which isn't evaluated: such verbs are
        // left out rather than shown where they don't belong.
        if (registry.Value(key, "AppliesTo") is not null)
            return null;
        if (registry.Value(key, "MultiSelectModel") is { } model && model.Equals("Single", StringComparison.OrdinalIgnoreCase) && targets.Count > 1)
            return null;

        string title = Label(registry, key);
        if (title.Length == 0)
            return null;

        // Cascading menus: the verb's own shell subkey, or one named by ExtendedSubCommandsKey.
        if (depth < 3)
        {
            string? subKey = registry.Value(key, "ExtendedSubCommandsKey") is { Length: > 0 } ext ? ext + @"\shell"
                : registry.Value(key, "SubCommands") is not null ? key + @"\shell"
                : null;
            if (subKey is not null)
            {
                List<ShellMenuItem> children = registry.Subkeys(subKey)
                    .Select(v => Verb(registry, subKey + @"\" + v, request, targets, run, icon, depth + 1))
                    .OfType<ShellMenuItem>()
                    .ToList();
                return ShellMenuItem.Submenu(title, icon, children);
            }
        }

        if (registry.Value(key + @"\command") is not { Length: > 0 } command)
            return null; // DelegateExecute / DropTarget verbs are COM objects
        return ShellMenuItem.Command(title, icon, () => run(command, targets));
    }

    // MUIVerb, else the default value, else the key name. A resource reference
    // ("@shell32.dll,-8506") is read where possible; a verb whose only labels are references
    // that can't be read is left out. Access keys removed.
    private static string Label(IClassesRegistry registry, string key)
    {
        string? Text(string? value) =>
            value is not { Length: > 0 } ? null
            : value.StartsWith('@') ? registry.ResolveText(value) is { Length: > 0 } resolved ? resolved : null
            : value;
        string? mui = registry.Value(key, "MUIVerb");
        string? text = registry.Value(key);
        string? label = Text(mui) ?? Text(text);
        if (label is null && (mui?.StartsWith('@') == true || text?.StartsWith('@') == true))
            return "";
        return ShellMenuItem.StripAccessKeys(label ?? key[(key.LastIndexOf('\\') + 1)..]).Trim();
    }

    /// <summary>
    /// Whether a command line takes the item (<c>%1</c>, <c>%L</c>, <c>%V</c>): it then runs once
    /// per item; otherwise once.
    /// </summary>
    public static bool TakesItem(string command) =>
        command.Contains("%1", StringComparison.Ordinal) || command.Contains("%L", StringComparison.OrdinalIgnoreCase)
        || command.Contains("%V", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Fills in a verb's command line: <c>%1 %L %V</c> the item, <c>%W</c> its folder, <c>%*</c>
    /// and <c>%2..%9</c> nothing, <c>%NAME%</c> variables through <paramref name="expand"/>.
    /// </summary>
    public static string FillCommandLine(string command, string item, string itemFolder, Func<string, string> expand)
    {
        string expanded = expand(command);
        StringBuilder sb = new();
        for (int i = 0; i < expanded.Length; i++)
        {
            if (expanded[i] != '%' || i + 1 >= expanded.Length)
            {
                sb.Append(expanded[i]);
                continue;
            }
            switch (expanded[i + 1])
            {
                case '1' or 'L' or 'l' or 'V' or 'v':
                    sb.Append(item);
                    i++;
                    break;
                case 'W' or 'w':
                    sb.Append(itemFolder);
                    i++;
                    break;
                case '*' or '~' or (>= '2' and <= '9'):
                    i++;
                    break;
                default:
                    sb.Append('%');
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Splits off the program: (program, the rest of the command line as written). An unquoted
    /// program path with spaces ("C:\Program Files\x\x.exe" arg) is taken up to ".exe", as
    /// CreateProcess does.
    /// </summary>
    public static (string Program, string Arguments) SplitProgram(string commandLine)
    {
        commandLine = commandLine.Trim();
        if (commandLine.StartsWith('"'))
        {
            int close = commandLine.IndexOf('"', 1);
            return close < 0 ? (commandLine[1..], "") : (commandLine[1..close], commandLine[(close + 1)..].Trim());
        }
        int exe = commandLine.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0 && commandLine[..exe].Contains(' '))
            return (commandLine[..(exe + 4)], commandLine[(exe + 4)..].Trim());
        int space = commandLine.IndexOf(' ');
        return space < 0 ? (commandLine, "") : (commandLine[..space], commandLine[(space + 1)..].Trim());
    }

    /// <summary>
    /// Splits a Windows command line into arguments the way programs' C runtimes do
    /// (CommandLineToArgvW): double quotes group, <c>\"</c> is a quote, backslashes elsewhere are
    /// literal; the program is split off by <see cref="SplitProgram"/>.
    /// </summary>
    public static IReadOnlyList<string> SplitWindowsCommandLine(string commandLine)
    {
        (string program, string rest) = SplitProgram(commandLine);
        List<string> args = [program];
        StringBuilder current = new();
        bool inQuotes = false, hasToken = false;
        for (int i = 0; i < rest.Length; i++)
        {
            char c = rest[i];
            if (c == '\\')
            {
                int slashes = 0;
                while (i < rest.Length && rest[i] == '\\')
                {
                    slashes++;
                    i++;
                }
                if (i < rest.Length && rest[i] == '"')
                {
                    current.Append('\\', slashes / 2);
                    if (slashes % 2 == 1)
                        current.Append('"');
                    else
                        inQuotes = !inQuotes;
                    hasToken = true;
                }
                else
                {
                    current.Append('\\', slashes);
                    i--;
                }
                continue;
            }
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (hasToken || current.Length > 0)
                    args.Add(current.ToString());
                current.Clear();
                hasToken = false;
            }
            else
                current.Append(c);
        }
        if (hasToken || current.Length > 0)
            args.Add(current.ToString());
        return args;
    }

    /// <summary>
    /// Runs a verb for each item (once, when the command doesn't take the item).
    /// </summary>
    public static IResult RunForEach(string command, IReadOnlyList<VerbTarget> targets, Func<VerbTarget, IResult> runOne)
    {
        foreach (VerbTarget target in targets)
        {
            IResult result = runOne(target);
            if (!result.IsOk || !TakesItem(command))
                return result;
        }
        return SimpleResult.Ok();
    }
}
