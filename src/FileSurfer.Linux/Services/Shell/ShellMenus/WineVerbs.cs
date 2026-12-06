using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell.ShellMenus;

/// <summary>
/// The right-click entries Windows programs installed in Wine registered as static verbs
/// (<c>*\shell\VSCode</c> = "Open w&amp;ith Code" with its <c>command</c>), looked up as
/// Explorer does (<see cref="ShellVerbs"/>) and run in their prefix with the item's Windows
/// path.
/// </summary>
/// <param name="helperDirectory">Where the shell menu helper is, for DelegateExecute verbs;
/// null leaves those out.</param>
public sealed class WineVerbs(Func<IReadOnlyList<WinePrefix>> prefixes, WineRegistryCache registries, string? helperDirectory = null) : IActionSource
{
    public IReadOnlyList<ShellMenuItem> Items(ActionContext context)
    {
        List<ShellMenuItem> items = new();
        HashSet<string> titles = new(StringComparer.OrdinalIgnoreCase); // the same program in two prefixes shows once
        foreach (WinePrefix prefix in prefixes())
            foreach (ShellMenuItem item in Items(prefix, registries.Get(prefix), context, Helper(prefix, registries.Get(prefix), helperDirectory, TimeSpan.FromSeconds(15))))
                if (titles.Add(item.Title))
                    items.Add(item);
        return items;
    }

    /// <summary>
    /// The entries one prefix gives for the context.
    /// </summary>
    public static IReadOnlyList<ShellMenuItem> Items(WinePrefix prefix, WineRegistry registry, ActionContext context, ShellExtensionHelper? helper = null) =>
        ShellVerbs.Items(
            registry,
            context.Request,
            Targets(context),
            (command, targets) => Run(prefix, command, targets, context.Request.Folder),
            ShellMenuOrigin.Wine,
            "wine",
            helper is null ? null : (clsid, verb) => helper.Execute(context.Request, clsid, verb)
        );

    /// <summary>
    /// The shell menu helper for a prefix (32-bit for a 32-bit prefix), with the Explorer
    /// commands the prefix's verbs name; null when it isn't there or the prefix can't run it.
    /// </summary>
    public static ShellExtensionHelper? Helper(WinePrefix prefix, WineRegistry registry, string? helperDirectory, TimeSpan timeout)
    {
        // Flatpak Bottles can't run a program from outside its sandbox.
        if (helperDirectory is null || (prefix.Launcher.Count > 0 && prefix.Launcher[^1] == "-e"))
            return null;
        string helper = Path.Combine(helperDirectory, registry.Is32Bit ? "winnux-shellmenu32.exe" : WineShellExtensions.HelperName);
        if (!File.Exists(helper))
            return null;
        Dictionary<string, string> environment = new(prefix.Environment) { ["WINEDEBUG"] = "-all" };
        return new ShellExtensionHelper(
            helper,
            prefix.Launcher,
            environment,
            prefix.ToWindowsPath,
            ShellMenuOrigin.Wine,
            timeout,
            request => ShellVerbs.ExplorerCommands(registry, request, request.IsBackground ? [new VerbTarget(request.Folder, true)] : request.Paths.Select(p => new VerbTarget(p, Directory.Exists(p))).ToList())
        );
    }

    /// <summary>
    /// The items as verbs see them (the open folder for the background).
    /// </summary>
    public static IReadOnlyList<VerbTarget> Targets(ActionContext context) =>
        context.Targets.Select(t => new VerbTarget(t.Path, t.IsDirectory)).ToList();

    /// <summary>
    /// Runs a verb's command line in the prefix, with the items' Windows paths and the prefix's
    /// folders for <c>%ProgramFiles%</c>-style variables.
    /// </summary>
    public static IResult Run(WinePrefix prefix, string command, IReadOnlyList<VerbTarget> targets, string folder) =>
        ShellVerbs.RunForEach(command, targets, target => Launch(prefix, CommandLine(prefix, command, prefix.ToWindowsPath(target.Path), prefix.ToWindowsPath(target.Parent)), folder));

    /// <summary>
    /// The program and arguments for one item.
    /// </summary>
    public static IReadOnlyList<string> CommandLine(WinePrefix prefix, string command, string item, string itemFolder) =>
        ShellVerbs.SplitWindowsCommandLine(ShellVerbs.FillCommandLine(command, item, itemFolder, c => ExpandVariables(prefix, c)));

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

    // Plain Wine: wine <program> <args>. Flatpak Bottles: bottles-cli wants the program's Unix
    // path and the arguments as one string.
    private static IResult Launch(WinePrefix prefix, IReadOnlyList<string> argv, string folder)
    {
        if (argv.Count == 0 || argv[0].Length == 0)
            return SimpleResult.Error("The program's command is empty.");
        if (prefix.Launcher.Count > 0 && prefix.Launcher[^1] == "-e")
        {
            List<string> command = [.. prefix.Launcher, ToUnixPath(prefix, argv[0])];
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

/// <summary>
/// Each prefix's registry, reread when <c>system.reg</c> or <c>user.reg</c> changes (a program
/// was installed or removed).
/// </summary>
public sealed class WineRegistryCache
{
    private readonly ConcurrentDictionary<string, (DateTime Stamp, WineRegistry Registry)> _registries = new(StringComparer.Ordinal);

    public WineRegistry Get(WinePrefix prefix)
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
}

/// <summary>
/// The menus Windows programs in Wine build at runtime (shell extension DLLs such as 7-Zip's):
/// the shell menu helper runs in each prefix that has context menu handlers registered for the
/// items, as a 32-bit or 64-bit program to match the prefix.
/// </summary>
public sealed class WineShellExtensions(
    Func<IReadOnlyList<WinePrefix>> prefixes,
    WineRegistryCache registries,
    MimeResolver mimes,
    string helperDirectory,
    TimeSpan timeout
) : IShellMenuProvider
{
    /// <summary>
    /// The helper's file name, next to Winnux's own files; the 32-bit build has "32" added.
    /// </summary>
    public const string HelperName = "winnux-shellmenu.exe";

    public async Task<IReadOnlyList<ShellMenuItem>> GetItemsAsync(ShellMenuRequest request, CancellationToken ct)
    {
        ActionContext context = new(request, mimes);
        List<Task<IReadOnlyList<ShellMenuItem>>> runs = new();
        foreach (WinePrefix prefix in prefixes())
        {
            WineRegistry registry = registries.Get(prefix);
            if (!HasHandlers(registry, context) || WineVerbs.Helper(prefix, registry, helperDirectory, timeout) is not { } helper)
                continue;
            runs.Add(helper.GetItemsAsync(request, ct));
        }
        IReadOnlyList<ShellMenuItem>[] results = await Task.WhenAll(runs).ConfigureAwait(false);
        return ShellMenuItem.TidySeparators(results.SelectMany(r => r.Append(ShellMenuItem.Separator)));
    }

    /// <summary>
    /// Whether any class key of the items has context menu handlers or Explorer commands (so
    /// Wine is started only where there's something to show).
    /// </summary>
    public static bool HasHandlers(WineRegistry registry, ActionContext context) =>
        ShellVerbs.ClassKeys(registry, context.Request.IsBackground, WineVerbs.Targets(context))
            .Any(key => registry.Subkeys(key + @"\shellex\ContextMenuHandlers").Count > 0)
        || ShellVerbs.ExplorerCommands(registry, context.Request, WineVerbs.Targets(context)).Count > 0;
}
