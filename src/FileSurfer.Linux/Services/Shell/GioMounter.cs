using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// Mounts network locations through GVfs with <c>gio mount</c>, like the desktop's file manager.
/// When the server wants a login, gio prints "User [x]: ", "Domain [x]: " and "Password: "
/// prompts; they're answered from the credentials dialog through gio's standard input (never
/// on its command line). The local folder comes from <c>gio info</c>'s "local path".
/// </summary>
public sealed partial class GioMounter(string? gioPath = null) : INetworkMounter
{
    private const int MaxAttempts = 3;

    public bool CanMount(string uri) => NetworkUri.IsNetwork(uri) && GioPath() is not null;

    // Tests pass a stand-in gio.
    private string? GioPath() =>
        gioPath ?? new[] { "/usr/bin/gio", "/bin/gio" }.FirstOrDefaultExisting();

    public async Task<ValueResult<string>> MountAsync(
        string uri,
        Func<NetworkAuthRequest, Task<NetworkCredentials?>> askCredentials,
        CancellationToken ct
    )
    {
        if (GioPath() is not { } gio)
            return ValueResult<string>.Error("Connecting to network locations needs GVfs (the gio command).");

        IResult mounted = await RunMountAsync(gio, uri, askCredentials, ct);
        if (!mounted.IsOk)
            return ValueResult<string>.Error(mounted);

        return await LocalPathAsync(gio, uri, ct);
    }

    private static async Task<IResult> RunMountAsync(
        string gio,
        string uri,
        Func<NetworkAuthRequest, Task<NetworkCredentials?>> askCredentials,
        CancellationToken ct
    )
    {
        ProcessStartInfo psi = new(gio)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("mount");
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(uri);

        using Process process = Process.Start(psi)!;
        Task<string> errors = process.StandardError.ReadToEndAsync(ct);
        StringBuilder transcript = new();
        StringBuilder line = new();
        NetworkCredentials? answers = null;
        int attempts = 0;
        char[] buffer = new char[1];

        try
        {
            while (await process.StandardOutput.ReadAsync(buffer, ct) > 0)
            {
                char c = buffer[0];
                transcript.Append(c);
                if (c == '\n')
                {
                    line.Clear();
                    continue;
                }
                line.Append(c);

                if (ParsePrompt(line.ToString()) is not { } prompt)
                    continue;

                // A new round of prompts (the first, or after a refused password) starts with
                // the user name or, for password-only servers, the password.
                bool startsRound = prompt.Kind == PromptKind.User || (prompt.Kind == PromptKind.Password && answers is null);
                if (startsRound || answers is null)
                {
                    if (++attempts > MaxAttempts)
                        break;
                    string text = transcript.ToString();
                    answers = await askCredentials(new NetworkAuthRequest(
                        Message(text, uri),
                        NeedsUser: text.Contains("User [", StringComparison.Ordinal) || prompt.Kind == PromptKind.User,
                        // gio asks for the domain after the user name, so for SMB it's expected.
                        NeedsDomain: text.Contains("Domain [", StringComparison.Ordinal)
                            || uri.StartsWith("smb:", StringComparison.OrdinalIgnoreCase),
                        DefaultUser: prompt.Kind == PromptKind.User ? prompt.Default : Environment.UserName,
                        DefaultDomain: "WORKGROUP",
                        Retry: attempts > 1
                    ));
                    if (answers is null)
                    {
                        process.Kill(entireProcessTree: true);
                        return SimpleResult.Error("Connecting was cancelled.");
                    }
                }

                string reply = prompt.Kind switch
                {
                    PromptKind.User => string.IsNullOrEmpty(answers.User) ? prompt.Default : answers.User,
                    PromptKind.Domain => string.IsNullOrEmpty(answers.Domain) ? prompt.Default : answers.Domain,
                    _ => answers.Password,
                };
                await process.StandardInput.WriteLineAsync(reply.AsMemory(), ct);
                await process.StandardInput.FlushAsync(ct);
                if (prompt.Kind == PromptKind.Password)
                    answers = null; // the next prompt, if any, means it was refused
                line.Clear();
            }

            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            return SimpleResult.Error("Connecting was cancelled.");
        }

        string error = (await errors).Trim();
        if (process.ExitCode == 0 || error.Contains("already mounted", StringComparison.OrdinalIgnoreCase))
            return SimpleResult.Ok();
        return SimpleResult.Error(string.IsNullOrEmpty(error) ? $"\"{uri}\" couldn't be opened." : error.Replace("gio: ", string.Empty, StringComparison.Ordinal));
    }

    private static async Task<ValueResult<string>> LocalPathAsync(string gio, string uri, CancellationToken ct)
    {
        ProcessStartInfo psi = new(gio)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("info");
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(uri);
        using Process process = Process.Start(psi)!;
        string output = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        return LocalPathFromInfo(output) is { } path && Directory.Exists(path)
            ? ValueResult<string>.Ok(path)
            : ValueResult<string>.Error($"\"{uri}\" was connected but has no local folder to open.");
    }

    /// <summary>
    /// Reads the "local path:" line of <c>gio info</c>.
    /// </summary>
    public static string? LocalPathFromInfo(string info)
    {
        foreach (string raw in info.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("local path:", StringComparison.OrdinalIgnoreCase))
                return line["local path:".Length..].Trim();
        }
        return null;
    }

    public enum PromptKind
    {
        User,
        Domain,
        Password,
    }

    public sealed record Prompt(PromptKind Kind, string Default);

    [GeneratedRegex(@"^(User|Domain)\s*\[(.*)\]:\s$")]
    private static partial Regex UserOrDomain();

    /// <summary>
    /// Recognizes gio's login prompts at the end of the current output line.
    /// </summary>
    public static Prompt? ParsePrompt(string line)
    {
        if (line == "Password: ")
            return new Prompt(PromptKind.Password, string.Empty);
        Match m = UserOrDomain().Match(line);
        if (!m.Success)
            return null;
        return new Prompt(m.Groups[1].Value == "User" ? PromptKind.User : PromptKind.Domain, m.Groups[2].Value);
    }

    // The explanation gio printed before the prompts ("Enter password for share ..."), or a
    // generic one.
    private static string Message(string transcript, string uri)
    {
        foreach (string raw in transcript.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length > 0 && ParsePrompt(raw) is null && !line.StartsWith("User", StringComparison.Ordinal)
                && !line.StartsWith("Domain", StringComparison.Ordinal) && !line.StartsWith("Password", StringComparison.Ordinal)
                && !line.Equals("Authentication Required", StringComparison.OrdinalIgnoreCase))
                return line;
        }
        return $"Enter your credentials to connect to {uri}";
    }
}

internal static class PathArrayExtensions
{
    public static string? FirstOrDefaultExisting(this string[] paths)
    {
        foreach (string path in paths)
            if (File.Exists(path))
                return path;
        return null;
    }
}
