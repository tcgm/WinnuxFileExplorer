using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileSurfer.Linux.Services.Shell;

namespace FileSurfer.Linux.Models.FileInformation;

/// <summary>
/// The desktop's thumbnailers (<c>/usr/share/thumbnailers/*.thumbnailer</c>), which GNOME and
/// other file managers use for PDFs, SVGs, HEIC and RAW photos, office documents, fonts...
/// Each names the MIME types it handles and an <c>Exec</c> line with <c>%s</c> (size),
/// <c>%u</c> (input URI), <c>%i</c> (input path) and <c>%o</c> (output PNG).
/// </summary>
public sealed class Thumbnailers
{
    private readonly Dictionary<string, string> _execByMime;

    private Thumbnailers(Dictionary<string, string> execByMime) => _execByMime = execByMime;

    /// <summary>
    /// Loads the thumbnailers of the data directories, keeping those whose program is installed.
    /// Earlier directories (the user's) win, as in the spec.
    /// </summary>
    public static Thumbnailers Load(IEnumerable<string>? dataDirs = null, Func<string, bool>? isInstalled = null)
    {
        isInstalled ??= IsInstalled;
        Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in dataDirs ?? DataDirs())
        {
            string folder = Path.Combine(dir, "thumbnailers");
            if (!Directory.Exists(folder))
                continue;
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(folder, "*.thumbnailer").Order(StringComparer.Ordinal).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (string file in files)
            {
                if (Parse(SafeRead(file)) is not { } entry)
                    continue;
                if (!isInstalled(entry.TryExec ?? DesktopExec.Tokenize(entry.Exec).FirstOrDefault() ?? string.Empty))
                    continue;
                foreach (string mime in entry.MimeTypes)
                    map.TryAdd(mime, entry.Exec);
            }
        }
        return new Thumbnailers(map);
    }

    public sealed record Entry(string Exec, string? TryExec, IReadOnlyList<string> MimeTypes);

    /// <summary>
    /// Reads the [Thumbnailer Entry] group of a .thumbnailer file.
    /// </summary>
    public static Entry? Parse(string text)
    {
        bool inGroup = false;
        string? exec = null, tryExec = null;
        List<string> mimes = [];
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith('['))
            {
                inGroup = line == "[Thumbnailer Entry]";
                continue;
            }
            if (!inGroup || line.StartsWith('#') || line.IndexOf('=') is not (> 0 and var eq))
                continue;
            string key = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim();
            switch (key)
            {
                case "Exec": exec = value; break;
                case "TryExec": tryExec = value; break;
                case "MimeType": mimes.AddRange(value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); break;
            }
        }
        return exec is null || mimes.Count == 0 ? null : new Entry(exec, tryExec, mimes);
    }

    /// <summary>
    /// The command for a file of <paramref name="mime"/>, or null when no thumbnailer handles it.
    /// </summary>
    public (string Program, List<string> Args)? Command(string mime, string input, string output, int size)
    {
        if (!_execByMime.TryGetValue(ToMimeType(mime), out string? exec))
            return null;
        List<string> tokens = DesktopExec.Tokenize(exec)
            .Select(t => Expand(t, input, output, size))
            .ToList();
        return tokens.Count == 0 ? null : (tokens[0], tokens.Skip(1).ToList());
    }

    public bool Handles(string mime) => _execByMime.ContainsKey(ToMimeType(mime));

    private static readonly string[] MediaTypes =
        ["application", "audio", "font", "image", "inode", "message", "model", "multipart", "text", "video", "x-content", "x-epoc"];

    /// <summary>
    /// "application/pdf" from the icon-name form "application-pdf" (as the globs map keeps it).
    /// </summary>
    public static string ToMimeType(string mime)
    {
        if (mime.Contains('/'))
            return mime;
        foreach (string media in MediaTypes)
            if (mime.StartsWith(media + "-", StringComparison.OrdinalIgnoreCase))
                return media + "/" + mime[(media.Length + 1)..];
        return mime;
    }

    private static string Expand(string token, string input, string output, int size)
    {
        System.Text.StringBuilder sb = new();
        for (int i = 0; i < token.Length; i++)
        {
            if (token[i] != '%' || i + 1 >= token.Length)
            {
                sb.Append(token[i]);
                continue;
            }
            char c = token[++i];
            sb.Append(c switch
            {
                's' => size.ToString(CultureInfo.InvariantCulture),
                'u' => DesktopExec.FileUri(input),
                'i' => input,
                'o' => output,
                '%' => "%",
                _ => string.Empty,
            });
        }
        return sb.ToString();
    }

    private static IEnumerable<string> DataDirs()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } dataHome
            ? dataHome
            : Path.Combine(home, ".local", "share");
        string dirs = Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } d ? d : "/usr/local/share:/usr/share";
        foreach (string dir in dirs.Split(':', StringSplitOptions.RemoveEmptyEntries))
            yield return dir;
    }

    private static string SafeRead(string file)
    {
        try
        {
            return File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static bool IsInstalled(string program)
    {
        if (program.Length == 0)
            return false;
        if (Path.IsPathRooted(program))
            return File.Exists(program);
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':'))
            if (dir.Length > 0 && File.Exists(Path.Combine(dir, program)))
                return true;
        return false;
    }
}
