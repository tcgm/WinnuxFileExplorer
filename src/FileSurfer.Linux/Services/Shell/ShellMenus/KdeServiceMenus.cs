using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell.ShellMenus;

/// <summary>
/// KDE service menus (Dolphin's right-click actions): <c>.desktop</c> files in
/// <c>kio/servicemenus</c> (KDE 6) or <c>kservices5/ServiceMenus</c> (KDE 5) with a
/// <c>MimeType</c> to match and <c>[Desktop Action x]</c> groups to run. Plasma 6 runs a user's
/// own service menu only when the file is executable; the same rule applies here.
/// </summary>
public sealed class KdeServiceMenus : IActionSource
{
    private readonly IReadOnlyList<(string Dir, bool User)> _dirs;
    private readonly IReadOnlyList<string> _languages;

    public KdeServiceMenus(IReadOnlyList<(string Dir, bool User)> dirs, IReadOnlyList<string> languages)
    {
        _dirs = dirs;
        _languages = languages;
    }

    public static KdeServiceMenus ForCurrentUser(IReadOnlyList<string> languages) =>
        new(
            XdgDirs.Data()
                .SelectMany(d => new[] { (Path.Combine(d.Dir, "kio", "servicemenus"), d.User), (Path.Combine(d.Dir, "kservices5", "ServiceMenus"), d.User) })
                .ToList(),
            languages
        );

    public IEnumerable<string> WatchedPaths => _dirs.Select(d => d.Dir);

    public IReadOnlyList<ShellMenuItem> Items(ActionContext context)
    {
        List<ShellMenuItem> items = new();
        HashSet<string> seen = new(StringComparer.Ordinal); // a user file hides the system one of the same name
        foreach ((string dir, bool user) in _dirs)
            foreach (string file in ActionFiles.List(dir, "*.desktop", recursive: true))
            {
                if (!seen.Add(Path.GetFileName(file)))
                    continue;
                if (user && dir.Contains("/kio/", StringComparison.Ordinal) && !ActionFiles.IsExecutable(file))
                    continue;
                if (ActionFiles.Read(file) is { } text)
                    items.AddRange(FromFile(KeyFile.Parse(text), file, context));
            }
        return items;
    }

    /// <summary>
    /// The entries one service menu file gives for the context.
    /// </summary>
    public IEnumerable<ShellMenuItem> FromFile(KeyFile file, string path, ActionContext context)
    {
        const string Entry = "Desktop Entry";
        if (!file.HasGroup(Entry) || file.GetBool(Entry, "Hidden", false) || file.GetBool(Entry, "NoDisplay", false))
            return [];
        if (file.Get(Entry, "TryExec") is { Length: > 0 } tryExec && !ActionRunner.OnPath(tryExec))
            return [];

        // KDE 5 listed the types under ServiceTypes, next to KonqPopupMenu/Plugin.
        IReadOnlyList<string> mimes = file.GetList(Entry, "MimeType") is { Count: > 0 } m
            ? m
            : file.GetList(Entry, "ServiceTypes").Concat(file.GetList(Entry, "X-KDE-ServiceTypes")).Where(t => t.Contains('/')).ToList();
        if (mimes.Count == 0 || !context.AllMatch(mimes))
            return [];
        if (file.GetList(Entry, "X-KDE-ExcludeMimeTypes") is { Count: > 0 } excluded && context.Targets.Any(t => excluded.Any(x => context.Mimes.Matches(t.Mime, x))))
            return [];
        if (file.GetList(Entry, "X-KDE-Protocols") is { Count: > 0 } protocols && !protocols.Contains("file"))
            return [];
        if (!CountAllowed(file, context.Targets.Count))
            return [];

        List<ShellMenuItem> actions = new();
        foreach (string id in file.GetList(Entry, "Actions"))
        {
            string group = "Desktop Action " + id;
            if (id == "_SEPARATOR_" || !file.HasGroup(group) || file.GetBool(group, "NoDisplay", false))
                continue;
            if (file.Get(group, "Exec") is not { Length: > 0 } exec || !ActionRunner.CanRun(exec))
                continue;
            string name = file.Get(group, "Name", _languages) ?? id;
            string? icon = file.Get(group, "Icon") ?? file.Get(Entry, "Icon");
            bool terminal = file.GetBool(group, "Terminal", false);
            IReadOnlyList<ActionTarget> targets = context.Targets;
            string folder = context.Request.Folder;
            actions.Add(ShellMenuItem.Command(name, icon, () => ActionRunner.RunExec(exec, targets, folder, terminal, name, icon, path)));
        }

        if (file.Get(Entry, "X-KDE-Submenu", _languages) is { Length: > 0 } submenu)
            return ShellMenuItem.Submenu(submenu, file.Get(Entry, "Icon"), actions) is { } sub ? [sub] : [];
        return actions;
    }

    // X-KDE-RequiredNumberOfUrls (a list of allowed counts), X-KDE-MinNumberOfUrls,
    // X-KDE-MaxNumberOfUrls.
    private static bool CountAllowed(KeyFile file, int count)
    {
        const string Entry = "Desktop Entry";
        if (file.GetList(Entry, "X-KDE-RequiredNumberOfUrls") is { Count: > 0 } required
            && !required.Any(r => int.TryParse(r, out int n) && n == count))
            return false;
        if (int.TryParse(file.Get(Entry, "X-KDE-MinNumberOfUrls"), out int min) && count < min)
            return false;
        if (int.TryParse(file.Get(Entry, "X-KDE-MaxNumberOfUrls"), out int max) && count > max)
            return false;
        return true;
    }
}

/// <summary>
/// A kind of action file the menu reads.
/// </summary>
public interface IActionSource
{
    /// <summary>
    /// The entries for the request.
    /// </summary>
    public IReadOnlyList<ShellMenuItem> Items(ActionContext context);
}

/// <summary>
/// The XDG data folders, the user's first.
/// </summary>
public static class XdgDirs
{
    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);

    public static IReadOnlyList<(string Dir, bool User)> Data()
    {
        string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d && Environment.GetEnvironmentVariable("FLATPAK_ID") is not { Length: > 0 }
            ? d
            : Path.Combine(Home, ".local", "share");
        string dataDirs = Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } dd ? dd : "/usr/local/share:/usr/share";
        return new[] { (dataHome, true) }
            .Concat(dataDirs.Split(':', StringSplitOptions.RemoveEmptyEntries).Select(x => (x, false)))
            .Distinct()
            .ToList();
    }
}

/// <summary>
/// Reading action files safely: a folder or file that can't be read is skipped.
/// </summary>
public static class ActionFiles
{
    public static IReadOnlyList<string> List(string dir, string pattern, bool recursive)
    {
        try
        {
            return Directory.Exists(dir)
                ? Directory.GetFiles(dir, pattern, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static string? Read(string file)
    {
        try
        {
            return File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static bool IsExecutable(string file)
    {
        try
        {
            return OperatingSystem.IsWindows()
                || (File.GetUnixFileMode(file) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
