using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux;

/// <summary>
/// The entries other programs add to the right-click menu, for other programs, without a
/// window (the Start menu's right-click menu has them as Explorer's does):
/// <list type="bullet">
/// <item><c>winnuxexplorer --shell-menu [--extended] PATH...</c> prints the entries as one line
/// of JSON (<see cref="ShellMenuJson"/>) each time another source answers, so the fast ones
/// show at once.</item>
/// <item><c>winnuxexplorer --shell-menu-run '["Title","Sub title"]' [--extended] PATH...</c> runs
/// the entry so named.</item>
/// </list>
/// </summary>
internal static class ShellMenuCli
{
    public const string ListFlag = "--shell-menu";
    public const string RunFlag = "--shell-menu-run";
    private const string ExtendedFlag = "--extended";

    /// <summary>
    /// Handles a <see cref="ListFlag"/> or <see cref="RunFlag"/> launch. Null when
    /// <paramref name="args"/> is neither; else the exit code.
    /// </summary>
    public static int? TryRun(string[] args)
    {
        if (args.Length == 0 || args[0] is not (ListFlag or RunFlag))
            return null;
        bool run = args[0] == RunFlag;
        IReadOnlyList<string>? wanted = null;
        int at = 1;
        if (run)
        {
            if (args.Length < 2 || ShellMenuJson.ParsePath(args[1]) is not { } path)
            {
                Console.Error.WriteLine("usage: winnuxexplorer --shell-menu-run '[\"Title\",...]' [--extended] PATH...");
                return 2;
            }
            wanted = path;
            at = 2;
        }
        bool extended = args.Skip(at).Contains(ExtendedFlag);
        string[] paths = args.Skip(at).Where(a => a != ExtendedFlag).Select(Path.GetFullPath).ToArray();
        if (paths.Length == 0)
        {
            Console.Error.WriteLine("winnuxexplorer: no files");
            return 2;
        }
        string folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(paths[0])) ?? "/";
        ShellMenuRequest request = new(folder, paths, extended);
        IShellMenuProvider provider = LinuxPlatformBootstrap.CreateShellMenuProvider(LinuxPlatformBootstrap.LoadExtToMime());

        using CancellationTokenSource cts = new();
        ShellMenuItem? found = null;
        void OnUpdate(IReadOnlyList<ShellMenuItem> items)
        {
            if (!run)
            {
                Console.Out.WriteLine(ShellMenuJson.Serialize(items));
                Console.Out.Flush();
            }
            else if (found is null && ShellMenuJson.Find(items, wanted!) is { } item)
            {
                found = item;
                cts.Cancel(); // the other sources aren't needed
            }
        }
        try
        {
            if (provider is CompositeShellMenuProvider composite)
                composite.GetItemsProgressivelyAsync(request, OnUpdate, cts.Token).GetAwaiter().GetResult();
            else
                OnUpdate(provider.GetItemsAsync(request, cts.Token).GetAwaiter().GetResult());
        }
        catch (OperationCanceledException)
        {
            // found it
        }
        if (!run)
            return 0;
        if (found?.Invoke is not { } invoke)
        {
            Console.Error.WriteLine("winnuxexplorer: no such entry: " + string.Join(" > ", wanted!));
            return 1;
        }
        if (invoke() is { IsOk: false } result)
        {
            Console.Error.WriteLine("winnuxexplorer: " + string.Join("; ", result.Errors));
            return 1;
        }
        return 0;
    }
}
