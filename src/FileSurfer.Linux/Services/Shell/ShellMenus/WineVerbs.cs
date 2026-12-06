using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell.ShellMenus;

/// <summary>
/// The right-click entries Windows programs installed in Wine registered: the static verbs of
/// <c>HKEY_CLASSES_ROOT</c> (<c>*\shell\VSCode</c> = "Open w&amp;ith Code" with its
/// <c>command</c>), looked up as Explorer does for the item's type, its ProgID, its perceived
/// type, all files, folders or the folder background. Each runs in its prefix with the item's
/// Windows path. Explorer's own standard verbs (open, print, runas...) are left to Winnux's
/// menu.
/// </summary>
public sealed class WineVerbs(Func<IReadOnlyList<WinePrefix>> prefixes) : IActionSource
{
    // Verbs Explorer itself (and Winnux's menu) already covers.
    private static readonly HashSet<string> StandardVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "opennew", "openas", "edit", "print", "printto", "explore", "find", "runas", "runasuser",
        "properties", "play", "preview", "cmd", "powershell", "openinnewwindow", "opennewwindow", "opennewprocess", "opennewtab", "pintohome",
    };

    private readonly ConcurrentDictionary<string, (DateTime Stamp, WineRegistry Registry)> _registries = new(StringComparer.Ordinal);

    public IReadOnlyList<ShellMenuItem> Items(ActionContext context)
    {
        List<ShellMenuItem> items = new();
        HashSet<string> titles = new(StringComparer.OrdinalIgnoreCase); // the same program in two prefixes shows once
        foreach (WinePrefix prefix in prefixes())
            foreach (ShellMenuItem item in Items(prefix, Registry(prefix), context))
                if (titles.Add(item.Title))
                    items.Add(item);
        return items;
    }

    // Reread when system.reg or user.reg changes (a program was installed or removed).
    private WineRegistry Registry(WinePrefix prefix)
    {
        DateTime stamp = new[] { "system.reg", "user.reg" }
            .Select(f => File.GetLastWriteTimeUtc(Path.Combine(prefix.Path, f)))
            .Max();
        if (_registries.TryGetValue(prefix.Path, out (DateTime Stamp, WineRegistry Registry) cached) && cached.Stamp == stamp)
            return cached.Registry;
        WineRegistry registry = WineRegistry.Load(prefix.Path);
        _registries[prefix.Path] = (stamp, registry);
        return registry;
    }

    /// <summary>
    /// The entries one prefix gives for the context.
    /// </summary>
    public static IReadOnlyList<ShellMenuItem> Items(WinePrefix prefix, WineRegistry registry, ActionContext context)
    {
        IReadOnlyList<string> classes = ClassKeys(registry, context);
        List<ShellMenuItem> items = new();
        HashSet<string> verbs = new(StringComparer.OrdinalIgnoreCase);
        foreach (string classKey in classes)
            foreach (string verb in registry.Subkeys(classKey + @"\shell"))
                if (!StandardVerbs.Contains(verb) && verbs.Add(verb)
                    && Verb(prefix, registry, classKey + @"\shell\" + verb, context) is { } item)
                    items.Add(item with { Origin = ShellMenuOrigin.Wine });
        return items;
    }

    /// <summary>
    /// The class keys whose verbs apply, in Explorer's order: for files the extension's ProgID,
    /// <c>SystemFileAssociations\.ext</c> and the perceived type, the extension itself, then
    /// <c>*</c> and <c>AllFilesystemObjects</c>; for folders <c>Directory</c>, <c>Folder</c>,
    /// <c>AllFilesystemObjects</c>; for the background <c>Directory\Background</c>. With several
    /// items, only classes every item has.
    /// </summary>
    public static IReadOnlyList<string> ClassKeys(WineRegistry registry, ActionContext context)
    {
        if (context.Request.IsBackground)
            return [@"Directory\Background"];
        IEnumerable<string>? common = null;
        foreach (ActionTarget target in context.Targets)
        {
            List<string> keys = new();
            if (target.IsDirectory)
                keys.AddRange(["Directory", "Folder", "AllFilesystemObjects"]);
            else
            {
                string ext = target.Extension.Length > 0 ? "." + target.Extension : "";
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

    // One verb key: its label, whether it shows here, and its command or submenu.
    private static ShellMenuItem? Verb(WinePrefix prefix, WineRegistry registry, string key, ActionContext context, int depth = 0)
    {
        if (registry.Value(key, "LegacyDisable") is not null || registry.Value(key, "ProgrammaticAccessOnly") is not null)
            return null;
        if (registry.Value(key, "Extended") is not null && !context.Request.Extended)
            return null;
        // AppliesTo is an Advanced Query Syntax condition, which isn't evaluated: such verbs are
        // left out rather than shown where they don't belong.
        if (registry.Value(key, "AppliesTo") is not null)
            return null;
        if (registry.Value(key, "MultiSelectModel") is { } model && model.Equals("Single", StringComparison.OrdinalIgnoreCase) && context.Targets.Count > 1)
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
                    .Select(v => Verb(prefix, registry, subKey + @"\" + v, context, depth + 1))
                    .OfType<ShellMenuItem>()
                    .ToList();
                return ShellMenuItem.Submenu(title, "wine", children);
            }
        }

        if (registry.Value(key + @"\command") is not { Length: > 0 } command)
            return null; // DelegateExecute / DropTarget verbs need COM, which a helper would run
        IReadOnlyList<ActionTarget> targets = context.Targets;
        string folder = context.Request.Folder;
        return ShellMenuItem.Command(title, "wine", () => Run(prefix, command, targets, folder));
    }

    // MUIVerb (unless it's a resource reference like "@shell32.dll,-8506"), else the default
    // value, else the key name; access keys removed.
    private static string Label(WineRegistry registry, string key)
    {
        string? label = registry.Value(key, "MUIVerb") is { Length: > 0 } mui && !mui.StartsWith('@') ? mui
            : registry.Value(key) is { Length: > 0 } text && !text.StartsWith('@') ? text
            : key[(key.LastIndexOf('\\') + 1)..];
        return ShellMenuItem.StripAccessKeys(label).Trim();
    }

    /// <summary>
    /// Runs a verb's command line: once per item when it takes one (<c>%1</c>, <c>%L</c>), with
    /// the item's Windows path; <c>%V</c> the folder (or item), <c>%W</c> its folder, <c>%*</c>
    /// nothing more; <c>%ProgramFiles%</c>-style variables as the prefix has them.
    /// </summary>
    public static IResult Run(WinePrefix prefix, string command, IReadOnlyList<ActionTarget> targets, string folder)
    {
        foreach (ActionTarget target in targets)
        {
            IReadOnlyList<string> argv = CommandLine(prefix, command, prefix.ToWindowsPath(target.Path), prefix.ToWindowsPath(target.Parent));
            IResult result = Launch(prefix, argv, folder);
            if (!result.IsOk)
                return result;
            if (!TakesItem(command))
                break; // a command without the item runs once
        }
        return SimpleResult.Ok();
    }

    private static bool TakesItem(string command) =>
        command.Contains("%1", StringComparison.Ordinal) || command.Contains("%L", StringComparison.OrdinalIgnoreCase)
        || command.Contains("%V", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Fills in a Windows command line and splits it into the program and its arguments.
    /// </summary>
    public static IReadOnlyList<string> CommandLine(WinePrefix prefix, string command, string item, string itemFolder)
    {
        string expanded = ExpandVariables(prefix, command);
        StringBuilder sb = new();
        for (int i = 0; i < expanded.Length; i++)
        {
            if (expanded[i] != '%' || i + 1 >= expanded.Length)
            {
                sb.Append(expanded[i]);
                continue;
            }
            char code = expanded[i + 1];
            switch (code)
            {
                case '1' or 'L' or 'l' or 'V' or 'v':
                    sb.Append(item);
                    i++;
                    break;
                case 'W' or 'w':
                    sb.Append(itemFolder);
                    i++;
                    break;
                case '*' or '~':
                    i++;
                    break;
                case >= '2' and <= '9':
                    i++;
                    break;
                default:
                    sb.Append('%');
                    break;
            }
        }
        return SplitWindowsCommandLine(sb.ToString());
    }

    // %ProgramFiles%, %SystemRoot%, %APPDATA%... with the prefix's folders.
    private static string ExpandVariables(WinePrefix prefix, string command)
    {
        if (!command.Contains('%'))
            return command;
        string user = @"C:\users\" + prefix.WindowsUserName();
        Dictionary<string, string> variables = new(StringComparer.OrdinalIgnoreCase)
        {
            ["ProgramFiles"] = @"C:\Program Files",
            ["ProgramFiles(x86)"] = @"C:\Program Files (x86)",
            ["ProgramW6432"] = @"C:\Program Files",
            ["CommonProgramFiles"] = @"C:\Program Files\Common Files",
            ["CommonProgramFiles(x86)"] = @"C:\Program Files (x86)\Common Files",
            ["SystemRoot"] = @"C:\windows",
            ["windir"] = @"C:\windows",
            ["SystemDrive"] = "C:",
            ["ProgramData"] = @"C:\ProgramData",
            ["USERPROFILE"] = user,
            ["APPDATA"] = user + @"\AppData\Roaming",
            ["LOCALAPPDATA"] = user + @"\AppData\Local",
            ["TEMP"] = user + @"\AppData\Local\Temp",
            ["TMP"] = user + @"\AppData\Local\Temp",
        };
        foreach ((string name, string value) in variables)
            command = command.Replace("%" + name + "%", value, StringComparison.OrdinalIgnoreCase);
        return command;
    }

    /// <summary>
    /// Splits a Windows command line the way programs' C runtimes do (CommandLineToArgvW):
    /// double quotes group, <c>\"</c> is a quote, backslashes elsewhere are literal. An unquoted
    /// program path with spaces ("C:\Program Files\x\x.exe" arg) is taken up to ".exe".
    /// </summary>
    public static IReadOnlyList<string> SplitWindowsCommandLine(string commandLine)
    {
        commandLine = commandLine.Trim();
        List<string> args = new();
        if (!commandLine.StartsWith('"')
            && commandLine.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) is int exe and > 0
            && commandLine[..exe].Contains(' '))
        {
            args.Add(commandLine[..(exe + 4)]);
            commandLine = commandLine[(exe + 4)..];
        }

        StringBuilder current = new();
        bool inQuotes = false, hasToken = false;
        for (int i = 0; i < commandLine.Length; i++)
        {
            char c = commandLine[i];
            if (c == '\\')
            {
                int slashes = 0;
                while (i < commandLine.Length && commandLine[i] == '\\')
                {
                    slashes++;
                    i++;
                }
                if (i < commandLine.Length && commandLine[i] == '"')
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

    // Plain Wine: wine <program> <args>. Flatpak Bottles: bottles-cli wants the program's Unix
    // path and the arguments as one string.
    private static IResult Launch(WinePrefix prefix, IReadOnlyList<string> argv, string folder)
    {
        if (argv.Count == 0)
            return SimpleResult.Error("The program's command is empty.");
        if (prefix.Launcher.Count > 0 && prefix.Launcher[^1] == "-e")
        {
            string program = ToUnixPath(prefix, argv[0]);
            List<string> command = [.. prefix.Launcher, program];
            if (argv.Count > 1)
                command.AddRange(["-a", string.Join(' ', argv.Skip(1).Select(QuoteWindowsArgument))]);
            return ActionRunner.Start(command, folder);
        }
        return ActionRunner.Start([.. prefix.Launcher, .. argv], folder, environment: prefix.Environment);
    }

    // C:\... inside the prefix's drive_c; other drives are left as they are.
    private static string ToUnixPath(WinePrefix prefix, string windowsPath) =>
        windowsPath.Length > 2 && char.ToUpperInvariant(windowsPath[0]) == 'C' && windowsPath[1] == ':'
            ? Path.Combine(prefix.Path, "drive_c", windowsPath[3..].Replace('\\', '/'))
            : windowsPath;

    private static string QuoteWindowsArgument(string arg) =>
        arg.Length > 0 && !arg.Any(c => char.IsWhiteSpace(c) || c == '"') ? arg : "\"" + arg.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
