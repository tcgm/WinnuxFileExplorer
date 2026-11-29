using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// Runs <see cref="ElevatedOperation"/>s as root through polkit's <c>pkexec</c>, which shows the
/// desktop's authentication dialog. Only the coreutils commands below are ever run, by absolute
/// path, with an argument list (no shell), "--" before every path, and no-clobber for mv/cp so
/// nothing is overwritten.
/// </summary>
public sealed class PkexecElevation : IElevation
{
    private const int PkexecDismissed = 126;
    private const int PkexecNotAuthorized = 127;

    private readonly Func<string, string?> _resolve;

    /// <param name="resolve">Finds a program's absolute path (default: /usr/bin, then /bin).</param>
    public PkexecElevation(Func<string, string?>? resolve = null) => _resolve = resolve ?? Resolve;

    /// <summary>
    /// Gets whether pkexec is installed.
    /// </summary>
    public bool IsAvailable => _resolve("pkexec") is not null;

    private static string? Resolve(string program) =>
        new[] { "/usr/bin", "/bin" }.Select(dir => Path.Combine(dir, program)).FirstOrDefault(File.Exists);

    /// <summary>
    /// Builds the command for an operation: the program's absolute path and its arguments.
    /// </summary>
    public (string Program, List<string> Args)? Command(ElevatedOperation op)
    {
        if (!op.IsValid())
            return null;

        (string program, List<string> args) = op.Kind switch
        {
            // rm never prompts here (no terminal), --interactive=never makes sure of it.
            ElevatedKind.Delete => ("rm", new List<string> { "-r", "--interactive=never", "--" }),
            ElevatedKind.CreateDirectory => ("mkdir", new List<string> { "--" }),
            ElevatedKind.Rename => ("mv", new List<string> { "-n", "-T", "--" }),
            ElevatedKind.Copy => ("cp", new List<string> { "-a", "-n", "-t", op.Target!, "--" }),
            _ => ("mv", new List<string> { "-n", "-t", op.Target!, "--" }),
        };
        args.AddRange(op.Sources);
        if (op.Kind == ElevatedKind.Rename)
            args.Add(op.Target!);

        return _resolve(program) is { } path ? (path, args) : null;
    }

    public IResult Run(ElevatedOperation operation)
    {
        if (_resolve("pkexec") is not { } pkexec)
            return SimpleResult.Error("Administrator permission needs polkit (pkexec), which isn't installed.");
        if (Command(operation) is not { } command)
            return SimpleResult.Error("This operation can't be run with administrator permission.");

        try
        {
            ProcessStartInfo psi = new(pkexec)
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            psi.ArgumentList.Add(command.Program);
            foreach (string arg in command.Args)
                psi.ArgumentList.Add(arg);

            using Process process = Process.Start(psi)!;
            string error = process.StandardError.ReadToEnd();
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode switch
            {
                0 => SimpleResult.Ok(),
                PkexecDismissed or PkexecNotAuthorized => SimpleResult.Error("Administrator permission wasn't given."),
                _ => SimpleResult.Error(string.IsNullOrWhiteSpace(error) ? $"The operation failed (exit code {process.ExitCode})." : error.Trim()),
            };
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }
}
