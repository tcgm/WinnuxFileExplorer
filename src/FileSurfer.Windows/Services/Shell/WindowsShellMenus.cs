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
public sealed class WindowsShellVerbs(IClassesRegistry registry) : IShellMenuProvider
{
    public Task<IReadOnlyList<ShellMenuItem>> GetItemsAsync(ShellMenuRequest request, CancellationToken ct) =>
        Task.Run(() =>
        {
            IReadOnlyList<VerbTarget> targets = (request.IsBackground ? [request.Folder] : request.Paths)
                .Select(p => new VerbTarget(p, Directory.Exists(p)))
                .ToList();
            return ShellVerbs.Items(registry, request, targets, (command, items) => Run(command, items, request.Folder), ShellMenuOrigin.System, null);
        }, ct);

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
        List<IShellMenuProvider> sources = [new WindowsShellVerbs(new WindowsClassesRegistry())];
        string helper = Path.Combine(AppContext.BaseDirectory, "winnux-shellmenu.exe");
        if (File.Exists(helper))
            sources.Add(new ShellExtensionHelper(helper, [], new Dictionary<string, string>(), path => path, ShellMenuOrigin.System, TimeSpan.FromSeconds(10)));
        return new CompositeShellMenuProvider(sources, TimeSpan.FromSeconds(12));
    }
}
