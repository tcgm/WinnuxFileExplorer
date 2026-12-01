using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// The Network folder on Linux, through GVfs: <c>gio list network:///</c> for the computers the
/// desktop discovered (Windows/Samba browsing and DNS-SD), <c>gio list smb://host/</c> for a
/// computer's shares. Opening a share mounts it like any smb:// address.
/// </summary>
public sealed class GioNetworkBrowser(string? gioPath = null) : INetworkBrowser
{
    private const string TargetAttribute = " standard::target-uri=";

    private string? Gio() => gioPath ?? new[] { "/usr/bin/gio", "/bin/gio" }.FirstOrDefault(File.Exists);

    public async Task<IReadOnlyList<NetworkPlace>> GetComputersAsync(CancellationToken ct)
    {
        if (Gio() is not { } gio || await ListAsync(gio, "network:///", ct) is not { Exit: 0 } listed)
            return [];
        return Computers(ParseList(listed.Output));
    }

    public bool IsComputerPath(string path) => HostOf(path) is not null;

    public async Task<ValueResult<IReadOnlyList<NetworkPlace>>> GetSharesAsync(string computerPath, CancellationToken ct)
    {
        if (HostOf(computerPath) is not { } host)
            return ValueResult<IReadOnlyList<NetworkPlace>>.Error($"\"{computerPath}\" isn't a computer.");
        if (Gio() is not { } gio)
            return ValueResult<IReadOnlyList<NetworkPlace>>.Error("Browsing the network needs GVfs (the gio command).");

        string uri = $"smb://{host}/";
        (int Exit, string Output, string Error)? listed = await ListAsync(gio, uri, ct);
        // A computer's share list is a mount of its own; connect anonymously, as a file
        // manager does, then list again.
        if (listed is { Exit: not 0 } && listed.Value.Error.Contains("not mounted", StringComparison.OrdinalIgnoreCase))
        {
            await RunAsync(gio, ["mount", "--", uri], ct);
            listed = await ListAsync(gio, uri, ct);
        }
        if (listed is not { Exit: 0 } ok)
            return ValueResult<IReadOnlyList<NetworkPlace>>.Error(
                listed?.Error.Replace("gio: ", string.Empty, StringComparison.Ordinal).Trim() is { Length: > 0 } message
                    ? message
                    : $"The shared folders of \"{host}\" couldn't be listed."
            );
        return ValueResult<IReadOnlyList<NetworkPlace>>.Ok(Shares(host, ParseList(ok.Output)));
    }

    /// <summary>
    /// Reads <c>gio list -d -a standard::target-uri</c> output: display name and target URI.
    /// </summary>
    public static IReadOnlyList<(string Name, string? Target)> ParseList(string output)
    {
        List<(string, string?)> entries = [];
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length == 0)
                continue;
            int at = line.LastIndexOf(TargetAttribute, StringComparison.Ordinal);
            entries.Add(at < 0 ? (line.Trim(), null) : (line[..at].Trim(), line[(at + TargetAttribute.Length)..].Trim()));
        }
        return entries;
    }

    /// <summary>
    /// The computers among network:/// entries: SMB hosts open as computers (their shares are
    /// listed); other discovered services open directly.
    /// </summary>
    public static IReadOnlyList<NetworkPlace> Computers(IEnumerable<(string Name, string? Target)> entries)
    {
        List<NetworkPlace> places = [];
        foreach ((string name, string? target) in entries)
        {
            if (string.IsNullOrEmpty(target) || !Uri.TryCreate(target, UriKind.Absolute, out Uri? uri) || uri.Host.Length == 0)
                continue; // e.g. "Windows Network" (the workgroup browser itself)
            string path = uri.Scheme == "smb" && uri.AbsolutePath.Trim('/').Length == 0
                ? $"smb://{uri.Host}"
                : target.TrimEnd('/');
            if (!places.Exists(p => p.Path == path))
                places.Add(new NetworkPlace(name, path));
        }
        return places;
    }

    /// <summary>
    /// A computer's shares as places to open (smb://host/share). Hidden admin shares ("C$")
    /// are left out, as in Explorer.
    /// </summary>
    public static IReadOnlyList<NetworkPlace> Shares(string host, IEnumerable<(string Name, string? Target)> entries) =>
        entries
            .Where(e => e.Name.Length > 0 && !e.Name.EndsWith('$'))
            .Select(e => new NetworkPlace(e.Name, $"smb://{host}/{Uri.EscapeDataString(e.Name)}"))
            .ToList();

    // smb://host or smb://host/ (no share yet) -> host.
    private static string? HostOf(string path)
    {
        if (!path.StartsWith("smb://", StringComparison.OrdinalIgnoreCase) || !Uri.TryCreate(path, UriKind.Absolute, out Uri? uri))
            return null;
        return uri.Host.Length > 0 && uri.AbsolutePath.Trim('/').Length == 0 ? uri.Host : null;
    }

    private static Task<(int Exit, string Output, string Error)?> ListAsync(string gio, string uri, CancellationToken ct) =>
        RunAsync(gio, ["list", "-d", "-a", "standard::target-uri", "--", uri], ct);

    private static async Task<(int Exit, string Output, string Error)?> RunAsync(string gio, string[] args, CancellationToken ct)
    {
        try
        {
            ProcessStartInfo psi = new(gio)
            {
                UseShellExecute = false,
                RedirectStandardInput = true, // closed at once: anonymous, never a password prompt
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string arg in args)
                psi.ArgumentList.Add(arg);
            using Process process = Process.Start(psi)!;
            process.StandardInput.Close();
            Task<string> output = process.StandardOutput.ReadToEndAsync(ct);
            Task<string> error = process.StandardError.ReadToEndAsync(ct);
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                return null;
            }
            return (process.ExitCode, await output, await error);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return null;
        }
    }
}
