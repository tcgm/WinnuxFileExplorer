using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;

namespace FileSurfer.Core.Services.Shell;

/// <summary>
/// Runs <c>winnux-shellmenu.exe</c>, the small Windows program that loads the shell extensions
/// registered for the items (7-Zip's submenu, TortoiseSVN...) and lists their right-click
/// entries, then runs the one chosen. It runs on its own, so an extension that crashes takes
/// only it down; on Linux it runs in a Wine prefix.
/// </summary>
/// <param name="helper">The helper's path.</param>
/// <param name="launcher">What runs it ("wine" for a prefix); empty to run it directly.</param>
/// <param name="environment">Variables for it (WINEPREFIX...).</param>
/// <param name="toWindowsPath">The helper's view of a path (Wine's Z:\... for Unix paths).</param>
/// <param name="origin">How the entries are marked.</param>
/// <param name="timeout">How long a listing may take.</param>
/// <param name="explorerCommands">The Explorer commands (CLSIDs) for a request: verbs with an
/// <c>ExplorerCommandHandler</c> and app packages' File Explorer entries.</param>
public sealed class ShellExtensionHelper(
    string helper,
    IReadOnlyList<string> launcher,
    IReadOnlyDictionary<string, string> environment,
    Func<string, string> toWindowsPath,
    ShellMenuOrigin origin,
    TimeSpan timeout,
    Func<ShellMenuRequest, IReadOnlyList<string>>? explorerCommands = null
) : IShellMenuProvider
{
    public async Task<IReadOnlyList<ShellMenuItem>> GetItemsAsync(ShellMenuRequest request, CancellationToken ct)
    {
        IReadOnlyList<string> commands = explorerCommands?.Invoke(request) ?? [];
        List<string> args = ["list", .. Target(request, commands)];
        string? output = await RunAsync(args, ct).ConfigureAwait(false);
        // Invoking names the same commands, so the helper numbers them the same way.
        return output is null ? [] : Parse(output, (handler, command) => Invoke(request, commands, handler, command), origin);
    }

    private IReadOnlyList<string> Target(ShellMenuRequest request, IReadOnlyList<string> commands) =>
        [
            .. request.Extended ? ["-x"] : Array.Empty<string>(),
            .. commands.SelectMany(c => new[] { "-c", c.StartsWith('{') ? c : "{" + c + "}" }),
            toWindowsPath(request.Folder),
            .. request.Paths.Select(toWindowsPath),
        ];

    private IResult Invoke(ShellMenuRequest request, IReadOnlyList<string> commands, int handler, int command) =>
        Start(request, ["invoke", handler.ToString(CultureInfo.InvariantCulture), command.ToString(CultureInfo.InvariantCulture), .. Target(request, commands)]);

    /// <summary>
    /// Runs a verb's DelegateExecute COM object with the request's items.
    /// </summary>
    public IResult Execute(ShellMenuRequest request, string clsid, string verb) =>
        Start(request, ["execute", clsid.StartsWith('{') ? clsid : "{" + clsid + "}", verb, .. Target(request, [])]);

    private IResult Start(ShellMenuRequest request, IReadOnlyList<string> args)
    {
        try
        {
            ProcessStartInfo psi = StartInfo(args);
            psi.WorkingDirectory = Directory.Exists(request.Folder) ? request.Folder : psi.WorkingDirectory;
            using Process? process = Process.Start(psi);
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error("The shell extension couldn't be run: " + ex.Message);
        }
    }

    private ProcessStartInfo StartInfo(IReadOnlyList<string> args)
    {
        IReadOnlyList<string> command = [.. launcher, helper, .. args];
        ProcessStartInfo psi = new(command[0])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (string arg in command.Skip(1))
            psi.ArgumentList.Add(arg);
        foreach ((string key, string value) in environment)
            psi.Environment[key] = value;
        return psi;
    }

    // The listing's output, or null when the helper fails or takes too long.
    private async Task<string?> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        try
        {
            using Process process = new() { StartInfo = StartInfo(args) };
            process.Start();
            _ = process.StandardError.ReadToEndAsync(ct); // extensions may chatter there
            Task<string> output = process.StandardOutput.ReadToEndAsync(ct);
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return null;
            }
            return process.ExitCode == 0 ? await output.ConfigureAwait(false) : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// The helper numbers Explorer commands (the -c CLSIDs) from this handler number.
    /// </summary>
    public const int ExplorerCommandBase = 1000;

    /// <summary>
    /// Builds the entries from the helper's lines
    /// (<c>depth \t handler \t command \t kind \t text</c>; kind <c>c</c> command, <c>d</c>
    /// disabled, <c>s</c> submenu, <c>-</c> separator). Disabled entries are left out, access
    /// keys removed, separators tidied.
    /// </summary>
    public static IReadOnlyList<ShellMenuItem> Parse(string output, Func<int, int, IResult> invoke, ShellMenuOrigin origin)
    {
        List<(int Depth, int Handler, int Command, string Kind, string Text)> lines = new();
        foreach (string raw in output.Split('\n'))
        {
            string[] parts = raw.TrimEnd('\r').Split('\t', 5);
            if (parts.Length == 5
                && int.TryParse(parts[0], CultureInfo.InvariantCulture, out int depth)
                && int.TryParse(parts[1], CultureInfo.InvariantCulture, out int handler)
                && int.TryParse(parts[2], CultureInfo.InvariantCulture, out int command))
                lines.Add((depth, handler, command, parts[3], parts[4]));
        }
        int index = 0;
        return Level(0);

        IReadOnlyList<ShellMenuItem> Level(int depth)
        {
            List<ShellMenuItem> items = new();
            int? lastHandler = null;
            while (index < lines.Count && lines[index].Depth >= depth)
            {
                (int d, int handler, int command, string kind, string text) = lines[index];
                if (d > depth)
                {
                    index++; // an orphan deeper line
                    continue;
                }
                index++;
                // Each extension's entries are a group of their own, as in Explorer; Explorer
                // commands (handlers from 1000) are verbs, listed together.
                if (depth == 0 && lastHandler is not null && lastHandler != handler && !(handler >= ExplorerCommandBase && lastHandler >= ExplorerCommandBase))
                    items.Add(ShellMenuItem.Separator);
                lastHandler = handler;
                string title = ShellMenuItem.StripAccessKeys(text).Trim();
                switch (kind)
                {
                    case "-":
                        items.Add(ShellMenuItem.Separator);
                        break;
                    case "s":
                        IReadOnlyList<ShellMenuItem> children = Level(depth + 1);
                        if (ShellMenuItem.Submenu(title, null, children) is { } submenu)
                            items.Add(submenu with { Origin = origin });
                        break;
                    case "c" when title.Length > 0:
                        items.Add(ShellMenuItem.Command(title, null, () => invoke(handler, command)) with { Origin = origin });
                        break;
                }
            }
            return ShellMenuItem.TidySeparators(items);
        }
    }
}
