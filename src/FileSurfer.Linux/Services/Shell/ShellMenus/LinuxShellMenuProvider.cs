using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Linux.Models.FileInformation;

namespace FileSurfer.Linux.Services.Shell.ShellMenus;

/// <summary>
/// The right-click entries other Linux programs add, read the way their file managers read
/// them (KDE service menus, Nemo actions, FileManager-Actions, scripts folders, Thunar custom
/// actions), then Winnux's built-in stand-ins for entries apps add only on Windows, then the
/// entries Windows programs installed in Wine registered.
/// </summary>
public sealed class LinuxShellMenuProvider(MimeResolver mimes, IReadOnlyList<IActionSource> sources) : IShellMenuProvider
{
    /// <summary>
    /// Every source, for the current user and desktop.
    /// </summary>
    public static LinuxShellMenuProvider ForCurrentUser(
        MimeResolver mimes,
        Func<string, FileSurfer.Core.Models.IResult> openTerminal,
        Func<IReadOnlyList<WinePrefix>> winePrefixes,
        WineRegistryCache wineRegistries,
        string? helperDirectory = null
    )
    {
        IReadOnlyList<string> languages = MimeDescriptions.Languages(
            Environment.GetEnvironmentVariable("LANGUAGE"),
            Environment.GetEnvironmentVariable("LC_ALL"),
            Environment.GetEnvironmentVariable("LC_MESSAGES"),
            Environment.GetEnvironmentVariable("LANG")
        );
        CachedApps apps = new(TimeSpan.FromSeconds(30));
        return new(
            mimes,
            [
                KdeServiceMenus.ForCurrentUser(languages),
                NemoActions.ForCurrentUser(languages),
                FileManagerActions.ForCurrentUser(languages),
                ThunarActions.ForCurrentUser(),
                ScriptFolders.ForCurrentUser(),
                new BuiltInActions(apps.Get, openTerminal),
                new WineVerbs(winePrefixes, wineRegistries, helperDirectory),
            ]
        );
    }

    public Task<IReadOnlyList<ShellMenuItem>> GetItemsAsync(ShellMenuRequest request, CancellationToken ct) =>
        Task.Run(() => Items(request), ct);

    /// <summary>
    /// The entries, in source order; a source that fails gives none.
    /// </summary>
    public IReadOnlyList<ShellMenuItem> Items(ShellMenuRequest request)
    {
        ActionContext context = new(request, mimes);
        List<ShellMenuItem> items = new();
        foreach (IActionSource source in sources)
        {
            try
            {
                items.AddRange(source.Items(context));
            }
            catch (Exception)
            {
                // A broken action file shouldn't take the menu down.
            }
        }
        return items;
    }

    /// <summary>
    /// The Wine prefixes, looked for again at most every interval. Inside the Flatpak there are
    /// none: the sandbox can't start the host's Wine.
    /// </summary>
    public sealed class CachedPrefixes(TimeSpan interval)
    {
        private IReadOnlyList<WinePrefix>? _prefixes;
        private DateTime _found;
        private readonly object _gate = new();

        public IReadOnlyList<WinePrefix> Get()
        {
            lock (_gate)
            {
                if (_prefixes is null || DateTime.UtcNow - _found > interval)
                {
                    _prefixes = Environment.GetEnvironmentVariable("FLATPAK_ID") is { Length: > 0 }
                        ? []
                        : WinePrefixes.Find(XdgDirs.Home, Environment.GetEnvironmentVariable, ActionRunner.OnPath);
                    _found = DateTime.UtcNow;
                }
                return _prefixes;
            }
        }
    }

    // The installed apps, reread at most every interval (a right-click shouldn't reparse every
    // .desktop file, but a newly installed app should show up soon).
    private sealed class CachedApps(TimeSpan interval)
    {
        private DesktopAppDatabase? _apps;
        private DateTime _loaded;
        private readonly object _gate = new();

        public DesktopAppDatabase Get()
        {
            lock (_gate)
            {
                if (_apps is null || DateTime.UtcNow - _loaded > interval)
                {
                    _apps = DesktopAppDatabase.LoadFromSystem();
                    _loaded = DateTime.UtcNow;
                }
                return _apps;
            }
        }
    }
}
