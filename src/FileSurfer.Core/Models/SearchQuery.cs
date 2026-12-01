using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace FileSurfer.Core.Models;

/// <summary>
/// A search box query the way Explorer reads it: name words (all must appear, in any order) plus
/// the filters its Search Tools › Refine menus add: <c>datemodified:this week</c>,
/// <c>kind:picture</c>, <c>size:large</c> and <c>type:.pdf</c>.
/// </summary>
public sealed partial class SearchQuery
{
    /// <summary>
    /// Date modified choices, as in Explorer's menu.
    /// </summary>
    public static readonly IReadOnlyList<string> DateChoices =
        ["today", "yesterday", "this week", "last week", "this month", "last month", "this year", "last year"];

    /// <summary>
    /// Kind choices.
    /// </summary>
    public static readonly IReadOnlyList<string> KindChoices =
        ["document", "folder", "link", "music", "picture", "program", "video", "archive"];

    /// <summary>
    /// Size choices with Explorer's ranges: empty (0 KB), tiny (0–16 KB), small (16 KB–1 MB),
    /// medium (1–128 MB), large (128 MB–1 GB), huge (1–4 GB), gigantic (over 4 GB).
    /// </summary>
    public static readonly IReadOnlyList<string> SizeChoices =
        ["empty", "tiny", "small", "medium", "large", "huge", "gigantic"];

    private const long KB = 1024;
    private const long MB = 1024 * KB;
    private const long GB = 1024 * MB;

    private static readonly Dictionary<string, HashSet<string>> KindExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["picture"] = [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".svg", ".heic", ".ico", ".raw", ".cr2", ".nef"],
        ["video"] = [".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".flv", ".mpg", ".mpeg"],
        ["music"] = [".mp3", ".flac", ".wav", ".ogg", ".m4a", ".aac", ".wma", ".opus"],
        ["document"] = [".txt", ".md", ".pdf", ".doc", ".docx", ".odt", ".rtf", ".xls", ".xlsx", ".ods", ".ppt", ".pptx", ".odp", ".csv", ".epub"],
        ["program"] = [".exe", ".msi", ".bat", ".cmd", ".sh", ".appimage", ".run", ".deb", ".rpm"],
        ["link"] = [".lnk", ".url", ".desktop"],
        ["archive"] = [".zip", ".7z", ".rar", ".tar", ".gz", ".bz2", ".xz", ".zst", ".tgz"],
    };

    /// <summary>
    /// Gets the name words (lowercase).
    /// </summary>
    public IReadOnlyList<string> Words { get; }

    public string? DateModified { get; }
    public string? Kind { get; }
    public string? Size { get; }
    public string? Type { get; }

    /// <summary>
    /// Gets the text a file must contain (<c>content:"..."</c>, lowercase).
    /// </summary>
    public string? Content { get; }

    private SearchQuery(IReadOnlyList<string> words, string? date, string? kind, string? size, string? type, string? content)
    {
        Words = words;
        DateModified = date;
        Kind = kind;
        Size = size;
        Type = type;
        Content = content;
    }

    // key:"quoted value" or key:value, where date phrases may span two words.
    [GeneratedRegex(@"\b(datemodified|kind|size|type|content):(?:""([^""]*)""|((?:this|last)\s+(?:week|month|year)|\S+))", RegexOptions.IgnoreCase)]
    private static partial Regex FilterPattern();

    public static SearchQuery Parse(string query)
    {
        string? date = null, kind = null, size = null, type = null, content = null;
        string rest = FilterPattern().Replace(query, m =>
        {
            string value = (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).Trim().ToLowerInvariant();
            value = Regex.Replace(value, @"\s+", " ");
            switch (m.Groups[1].Value.ToLowerInvariant())
            {
                case "datemodified": date = value; break;
                case "kind": kind = value; break;
                case "size": size = value; break;
                case "content": content = value.Length > 0 ? value : null; break;
                default: type = value.StartsWith('.') ? value : "." + value; break;
            }
            return " ";
        });
        string[] words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(w => w.ToLowerInvariant())
            .ToArray();
        return new SearchQuery(words, date, kind, size, type, content);
    }

    /// <summary>
    /// Gets whether the query has anything to search for.
    /// </summary>
    public bool IsEmpty => Words.Count == 0 && DateModified is null && Kind is null && Size is null && Type is null && Content is null;

    /// <summary>
    /// Returns <paramref name="query"/> with the filter <paramref name="key"/> set to
    /// <paramref name="value"/> (replacing any previous one), as the Refine menus do.
    /// </summary>
    public static string WithFilter(string query, string key, string value)
    {
        string without = Regex.Replace(
            FilterPattern().Replace(query, m => string.Equals(m.Groups[1].Value, key, StringComparison.OrdinalIgnoreCase) ? " " : m.Value),
            @"\s+",
            " "
        ).Trim();
        string token = value.Contains(' ') ? $"{key}:\"{value}\"" : $"{key}:{value}";
        return (without.Length == 0 ? token : $"{without} {token}");
    }

    /// <summary>
    /// Gets whether an entry matches. <paramref name="now"/> anchors the date filters.
    /// </summary>
    public bool Matches(string name, bool isDirectory, DateTime lastModified, long? sizeB, DateTime now) =>
        NameMatches(name) && FiltersMatch(name, isDirectory, lastModified, sizeB, now);

    /// <summary>
    /// Gets whether every name word appears in <paramref name="name"/>.
    /// </summary>
    public bool NameMatches(string name)
    {
        string lowerName = name.ToLowerInvariant();
        foreach (string word in Words)
            if (!lowerName.Contains(word, StringComparison.Ordinal))
                return false;
        return true;
    }

    /// <summary>
    /// Gets whether an entry passes the Refine filters (date, kind, size, type), ignoring the
    /// name words and <see cref="Content"/>.
    /// </summary>
    public bool FiltersMatch(string name, bool isDirectory, DateTime lastModified, long? sizeB, DateTime now)
    {
        string ext = isDirectory ? string.Empty : Path.GetExtension(name).ToLowerInvariant();
        if (Type is not null && (isDirectory || !string.Equals(ext, Type, StringComparison.OrdinalIgnoreCase)))
            return false;

        if (Kind is not null)
        {
            bool kindMatch = Kind == "folder"
                ? isDirectory
                : !isDirectory && KindExtensions.TryGetValue(Kind, out HashSet<string>? exts) && exts.Contains(ext);
            if (!kindMatch)
                return false;
        }

        if (Size is not null)
        {
            if (isDirectory || sizeB is not { } bytes || !InSize(Size, bytes))
                return false;
        }

        if (DateModified is not null && DateRange(DateModified, now) is var (from, to) && (lastModified < from || lastModified >= to))
            return false;

        return true;
    }

    /// <summary>
    /// The largest file whose contents are searched; bigger files are skipped, as are files that
    /// look binary.
    /// </summary>
    public const long MaxContentSearchBytes = 20 * 1024 * 1024;

    /// <summary>
    /// Gets whether the text file at <paramref name="path"/> contains every one of
    /// <paramref name="needles"/> (lowercase), case-insensitively. Binary files (a NUL in the
    /// first 8 KB), files over <see cref="MaxContentSearchBytes"/> and unreadable files don't.
    /// </summary>
    public static bool FileContains(string path, IReadOnlyCollection<string> needles)
    {
        if (needles.Count == 0)
            return true;
        try
        {
            FileInfo info = new(path);
            if (!info.Exists || info.Length > MaxContentSearchBytes)
                return false;
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] head = new byte[(int)Math.Min(8192, info.Length)];
            int read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            if (Array.IndexOf(head, (byte)0, 0, read) >= 0)
                return false;
            stream.Position = 0;
            using StreamReader reader = new(stream, detectEncodingFromByteOrderMarks: true);
            string text = reader.ReadToEnd();
            foreach (string needle in needles)
                if (text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0)
                    return false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool InSize(string size, long b) =>
        size switch
        {
            "empty" => b == 0,
            "tiny" => b > 0 && b <= 16 * KB,
            "small" => b > 16 * KB && b <= MB,
            "medium" => b > MB && b <= 128 * MB,
            "large" => b > 128 * MB && b <= GB,
            "huge" => b > GB && b <= 4 * GB,
            "gigantic" => b > 4 * GB,
            _ => true,
        };

    /// <summary>
    /// Gets the [from, to) range of a date choice, in local time; null for an unknown choice.
    /// </summary>
    public static (DateTime From, DateTime To)? DateRange(string choice, DateTime now)
    {
        DateTime today = now.Date;
        DayOfWeek first = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        DateTime weekStart = today.AddDays(-(((int)today.DayOfWeek - (int)first + 7) % 7));
        DateTime monthStart = new(today.Year, today.Month, 1);
        DateTime yearStart = new(today.Year, 1, 1);
        return choice switch
        {
            "today" => (today, today.AddDays(1)),
            "yesterday" => (today.AddDays(-1), today),
            "this week" => (weekStart, weekStart.AddDays(7)),
            "last week" => (weekStart.AddDays(-7), weekStart),
            "this month" => (monthStart, monthStart.AddMonths(1)),
            "last month" => (monthStart.AddMonths(-1), monthStart),
            "this year" => (yearStart, yearStart.AddYears(1)),
            "last year" => (yearStart.AddYears(-1), yearStart),
            _ => null,
        };
    }
}
