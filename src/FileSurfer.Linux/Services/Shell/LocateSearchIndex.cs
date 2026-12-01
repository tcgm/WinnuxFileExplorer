using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// Searches through the system's file name database with <c>plocate</c> (or <c>locate</c>), so
/// results show at once. The database is updated daily, so the search's folder crawl still adds
/// newer files; folders the database skips (<c>PRUNEPATHS</c> in <c>/etc/updatedb.conf</c>) aren't
/// asked about.
/// </summary>
public sealed class LocateSearchIndex : ISearchIndex
{
    /// <summary>
    /// The most results taken from the database for one search.
    /// </summary>
    public const int MaxResults = 20000;

    private readonly Lazy<string?> _program = new(() => new[] { "plocate", "locate" }.FirstOrDefault(OnPath));
    private readonly Lazy<string[]> _pruned = new(() => ReadPrunePaths("/etc/updatedb.conf"));

    public string Name => _program.Value ?? "locate";

    public async Task<IReadOnlyList<string>?> FindAsync(IReadOnlyList<string> words, string root, bool recursive, CancellationToken ct)
    {
        if (words.Count == 0 || _program.Value is not { } program || IsPruned(root, _pruned.Value))
            return null;

        ProcessStartInfo psi = new(program)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string arg in Arguments(words))
            psi.ArgumentList.Add(arg);

        using Process? process = Process.Start(psi);
        if (process is null)
            return null;
        Task<string> output = process.StandardOutput.ReadToEndAsync(ct);
        _ = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        // 1 is "nothing found"; anything else (no database...) means the index can't answer.
        return process.ExitCode switch
        {
            0 => Filter(await output, root, recursive, words),
            1 => [],
            _ => null,
        };
    }

    /// <summary>
    /// The locate arguments: case-insensitive, base names only, NUL-separated, limited. The
    /// longest word narrows the database; the others are checked on the results.
    /// </summary>
    public static string[] Arguments(IReadOnlyList<string> words)
    {
        string longest = words.OrderByDescending(w => w.Length).First();
        return ["-i", "-b", "-0", "-l", MaxResults.ToString(System.Globalization.CultureInfo.InvariantCulture), "--", longest];
    }

    /// <summary>
    /// Keeps the results under <paramref name="root"/> (directly in it unless
    /// <paramref name="recursive"/>) whose names contain every word.
    /// </summary>
    public static List<string> Filter(string nulSeparated, string root, bool recursive, IReadOnlyList<string> words)
    {
        string prefix = root.EndsWith('/') ? root : root + "/";
        List<string> found = [];
        foreach (string path in nulSeparated.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!path.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            if (!recursive && path.IndexOf('/', prefix.Length) >= 0)
                continue;
            string name = Path.GetFileName(path);
            if (words.All(w => name.Contains(w, StringComparison.OrdinalIgnoreCase)))
                found.Add(path);
        }
        return found;
    }

    /// <summary>
    /// Gets whether <paramref name="root"/> is in (or is) a folder the database skips.
    /// </summary>
    public static bool IsPruned(string root, IEnumerable<string> prunePaths)
    {
        string dir = root.TrimEnd('/');
        return prunePaths.Any(p =>
        {
            string pruned = p.TrimEnd('/');
            return pruned.Length > 0 && (dir == pruned || dir.StartsWith(pruned + "/", StringComparison.Ordinal));
        });
    }

    /// <summary>
    /// Reads <c>PRUNEPATHS="..."</c> from updatedb.conf text.
    /// </summary>
    public static string[] ParsePrunePaths(string conf)
    {
        foreach (string line in conf.Split('\n'))
        {
            string trimmed = line.Trim();
            if (!trimmed.StartsWith("PRUNEPATHS", StringComparison.Ordinal))
                continue;
            int eq = trimmed.IndexOf('=');
            if (eq < 0)
                continue;
            return trimmed[(eq + 1)..].Trim().Trim('"', '\'').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        }
        return [];
    }

    private static string[] ReadPrunePaths(string confPath)
    {
        try
        {
            return File.Exists(confPath) ? ParsePrunePaths(File.ReadAllText(confPath)) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool OnPath(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Any(dir => File.Exists(Path.Combine(dir, program)));
}
