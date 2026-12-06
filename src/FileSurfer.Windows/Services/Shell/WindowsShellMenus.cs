using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;
using Microsoft.Win32;

namespace FileSurfer.Windows.Services.Shell;

/// <summary>
/// <c>HKEY_CLASSES_ROOT</c> of this PC (the per-user classes over the machine's, as Windows
/// merges them).
/// </summary>
public sealed class WindowsClassesRegistry : IClassesRegistry
{
    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, System.Text.StringBuilder output, int outputSize, IntPtr reserved);

    // "@C:\...\VSLauncherUI.dll,-1002" read from the DLL's string table, as Explorer does.
    public string? ResolveText(string reference)
    {
        System.Text.StringBuilder text = new(1024);
        return SHLoadIndirectString(Environment.ExpandEnvironmentVariables(reference), text, text.Capacity, IntPtr.Zero) == 0 ? text.ToString() : null;
    }

    public string? Value(string key, string name = "")
    {
        try
        {
            using RegistryKey? opened = Registry.ClassesRoot.OpenSubKey(key);
            return opened?.GetValue(name.Length == 0 ? null : name) switch
            {
                string text => text,
                null => null,
                _ => "", // a present non-string value (Extended, LegacyDisable...) counts as present
            };
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    public IReadOnlyList<string> Subkeys(string key)
    {
        try
        {
            using RegistryKey? opened = Registry.ClassesRoot.OpenSubKey(key);
            return opened?.GetSubKeyNames() ?? [];
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }
}

/// <summary>
/// The right-click entries programs registered as static verbs (<c>*\shell\VSCode</c> = "Open
/// w&amp;ith Code"...), looked up as Explorer does and run with the item's path.
/// </summary>
/// <param name="helper">Runs DelegateExecute verbs; null leaves them out.</param>
public sealed class WindowsShellVerbs(IClassesRegistry registry, ShellExtensionHelper? helper) : IShellMenuProvider
{
    public Task<IReadOnlyList<ShellMenuItem>> GetItemsAsync(ShellMenuRequest request, CancellationToken ct) =>
        Task.Run(() =>
            ShellVerbs.Items(
                registry,
                request,
                Targets(request),
                (command, items) => Run(command, items, request.Folder),
                ShellMenuOrigin.System,
                null,
                helper is null ? null : (clsid, verb) => helper.Execute(request, clsid, verb)
            ), ct);

    /// <summary>
    /// The items as verbs see them (the open folder for the background).
    /// </summary>
    public static IReadOnlyList<VerbTarget> Targets(ShellMenuRequest request) =>
        (request.IsBackground ? [request.Folder] : request.Paths).Select(p => new VerbTarget(p, Directory.Exists(p))).ToList();

    /// <summary>
    /// Runs a verb's command line for each item, as CreateProcess would: the program, then the
    /// rest of the line as written, with %1 / %V / %W and environment variables filled in.
    /// </summary>
    public static IResult Run(string command, IReadOnlyList<VerbTarget> targets, string folder) =>
        ShellVerbs.RunForEach(command, targets, target =>
        {
            string line = ShellVerbs.FillCommandLine(command, target.Path, target.Parent, Environment.ExpandEnvironmentVariables);
            (string program, string arguments) = ShellVerbs.SplitProgram(line);
            try
            {
                using Process? process = Process.Start(new ProcessStartInfo(program, arguments)
                {
                    UseShellExecute = false,
                    WorkingDirectory = Directory.Exists(folder) ? folder : Environment.CurrentDirectory,
                });
                return SimpleResult.Ok();
            }
            catch (Exception ex)
            {
                return SimpleResult.Error($"\"{program}\" couldn't be started: {ex.Message}");
            }
        });

    /// <summary>
    /// Every source on Windows: static verbs, then shell extensions through the helper next to
    /// Winnux's program (when it was built).
    /// </summary>
    public static IShellMenuProvider ForThisPc()
    {
        WindowsClassesRegistry registry = new();
        string path = Path.Combine(AppContext.BaseDirectory, "winnux-shellmenu.exe");
        if (!File.Exists(path))
            return new CompositeShellMenuProvider([new WindowsShellVerbs(registry, null)], TimeSpan.FromSeconds(5));

        PackagedContextMenus packages = new();
        // Explorer commands: verbs with an ExplorerCommandHandler, then app packages' entries.
        IReadOnlyList<string> Commands(ShellMenuRequest request)
        {
            IReadOnlyList<VerbTarget> targets = Targets(request);
            return ShellVerbs.ExplorerCommands(registry, request, targets)
                .Concat(packages.CommandsFor(registry, request.IsBackground, targets))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        ShellExtensionHelper helper = new(path, [], new Dictionary<string, string>(), p => p, ShellMenuOrigin.System, TimeSpan.FromSeconds(10), Commands);
        return new CompositeShellMenuProvider([new WindowsShellVerbs(registry, helper), helper], TimeSpan.FromSeconds(12));
    }
}

/// <summary>
/// The File Explorer entries app packages declare (<c>windows.fileExplorerContextMenus</c> in
/// their AppxManifest.xml, as Photos' "Edit with Photos" and many Windows 11 apps do): each an
/// item type (<c>*</c>, <c>.jpg</c>, <c>Directory</c>, <c>Directory\Background</c>...) and an
/// Explorer command's CLSID. The user's packages are found through the package repository's
/// <c>PackageRootFolder</c> values, and reread when the set of packages changes.
/// </summary>
public sealed class PackagedContextMenus
{
    private const string Repository = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    private readonly object _gate = new();
    private string? _stamp;
    private IReadOnlyList<(string Type, string Clsid)> _entries = [];

    /// <summary>
    /// The commands for the items: every item must be of the declared type.
    /// </summary>
    public IReadOnlyList<string> CommandsFor(IClassesRegistry registry, bool background, IReadOnlyList<VerbTarget> targets) =>
        Entries()
            .Where(e => background
                ? e.Type.Equals(@"Directory\Background", StringComparison.OrdinalIgnoreCase)
                : targets.All(t => Applies(registry, e.Type, t)))
            .Select(e => e.Clsid)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Whether a declared item type covers an item: "*" any file, ".ext" files of that type (or
    /// its ProgID), "Directory" / "Folder" folders.
    /// </summary>
    public static bool Applies(IClassesRegistry registry, string type, VerbTarget target) =>
        target.IsDirectory
            ? type.Equals("Directory", StringComparison.OrdinalIgnoreCase) || type.Equals("Folder", StringComparison.OrdinalIgnoreCase)
            : type == "*"
                || type.Equals(target.Extension, StringComparison.OrdinalIgnoreCase)
                || (target.Extension.Length > 0 && registry.Value(target.Extension) is { Length: > 0 } progId && type.Equals(progId, StringComparison.OrdinalIgnoreCase));

    private IReadOnlyList<(string Type, string Clsid)> Entries()
    {
        lock (_gate)
        {
            using RegistryKey? packages = Registry.CurrentUser.OpenSubKey(Repository);
            string[] names = packages?.GetSubKeyNames() ?? [];
            string stamp = string.Join('|', names);
            if (stamp == _stamp)
                return _entries;
            List<(string, string)> entries = new();
            foreach (string name in names)
            {
                try
                {
                    using RegistryKey? package = packages!.OpenSubKey(name);
                    if (package?.GetValue("PackageRootFolder") is string root)
                        entries.AddRange(FromManifest(Path.Combine(root, "AppxManifest.xml")));
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                {
                    // An unreadable package adds nothing.
                }
            }
            _stamp = stamp;
            return _entries = entries;
        }
    }

    /// <summary>
    /// The (item type, CLSID) pairs a manifest declares.
    /// </summary>
    public static IReadOnlyList<(string Type, string Clsid)> FromManifest(string manifest)
    {
        if (!File.Exists(manifest))
            return [];
        try
        {
            return FromXml(System.Xml.Linq.XDocument.Load(manifest));
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static IReadOnlyList<(string Type, string Clsid)> FromXml(System.Xml.Linq.XDocument document) =>
        document.Descendants()
            .Where(e => e.Name.LocalName == "Extension" && (string?)e.Attribute("Category") == "windows.fileExplorerContextMenus")
            .SelectMany(e => e.Descendants().Where(d => d.Name.LocalName == "ItemType"))
            .SelectMany(item => item.Elements()
                .Where(v => v.Name.LocalName == "Verb" && v.Attribute("Clsid") is not null)
                .Select(v => ((string?)item.Attribute("Type") ?? "", "{" + ((string)v.Attribute("Clsid")!).Trim('{', '}') + "}")))
            .Where(p => p.Item1.Length > 0)
            .ToList();
}
