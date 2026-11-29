using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

namespace FileSurfer.Linux.Models.FileInformation;

/// <summary>
/// Human-readable file type names from shared-mime-info ("PNG image", "PDF document"), the
/// names GNOME and KDE show, localized to the user's language. Lookups are cached per type.
/// </summary>
public sealed class MimeDescriptions
{
    private readonly Func<string, string?> _readTypeXml;
    private readonly IReadOnlyList<string> _languages;
    private readonly ConcurrentDictionary<string, string?> _cache = new(StringComparer.Ordinal);

    /// <param name="readTypeXml">Returns the XML for a MIME type ("image/png"), or null.</param>
    /// <param name="languages">Preferred languages, most specific first ("de_DE", "de").</param>
    public MimeDescriptions(Func<string, string?> readTypeXml, IReadOnlyList<string> languages)
    {
        _readTypeXml = readTypeXml;
        _languages = languages;
    }

    /// <summary>
    /// Gets descriptions for the system's shared-mime-info database and the user's locale.
    /// </summary>
    public static MimeDescriptions ForSystem() =>
        new(
            type =>
            {
                foreach (string dir in MimeDirs())
                {
                    string path = Path.Combine(dir, type + ".xml");
                    try
                    {
                        if (File.Exists(path))
                            return File.ReadAllText(path);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Try the next directory.
                    }
                }
                return null;
            },
            Languages(
                Environment.GetEnvironmentVariable("LANGUAGE"),
                Environment.GetEnvironmentVariable("LC_ALL"),
                Environment.GetEnvironmentVariable("LC_MESSAGES"),
                Environment.GetEnvironmentVariable("LANG")
            )
        );

    private static IEnumerable<string> MimeDirs()
    {
        string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        string dataDirs = Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } dirs
            ? dirs
            : "/usr/local/share:/usr/share";
        return new[] { dataHome }.Concat(dataDirs.Split(':', StringSplitOptions.RemoveEmptyEntries)).Select(d => Path.Combine(d, "mime"));
    }

    /// <summary>
    /// Turns locale variables (in priority order; LANGUAGE may list several, separated by ':')
    /// into language tags to try: "de_DE.UTF-8@euro" gives "de_DE", then "de".
    /// </summary>
    public static IReadOnlyList<string> Languages(params string?[] variables)
    {
        List<string> result = new();
        foreach (string? variable in variables)
        {
            if (string.IsNullOrWhiteSpace(variable))
                continue;
            foreach (string locale in variable.Split(':', StringSplitOptions.RemoveEmptyEntries))
            {
                string tag = locale.Split('.', '@')[0];
                if (tag is "C" or "POSIX" || tag.Length == 0)
                    continue;
                if (!result.Contains(tag))
                    result.Add(tag);
                string language = tag.Split('_')[0];
                if (!result.Contains(language))
                    result.Add(language);
            }
            break; // the first variable that is set wins, as gettext does
        }
        return result;
    }

    /// <summary>
    /// Gets the description of <paramref name="mimeType"/> ("image/png"), or null if unknown.
    /// </summary>
    public string? Describe(string mimeType) =>
        _cache.GetOrAdd(mimeType, type => _readTypeXml(type) is { } xml ? Capitalize(Comment(xml, _languages)) : null);

    // Some descriptions start lowercase ("plain text document"); Explorer's type names don't.
    private static string? Capitalize(string? text) =>
        string.IsNullOrEmpty(text) || char.IsUpper(text[0])
            ? text
            : char.ToUpper(text[0], System.Globalization.CultureInfo.CurrentCulture) + text[1..];

    /// <summary>
    /// Picks the <c>&lt;comment&gt;</c> for the first matching language, else the untranslated one.
    /// </summary>
    public static string? Comment(string xml, IReadOnlyList<string> languages)
    {
        Dictionary<string, string> comments = new(StringComparer.Ordinal);
        try
        {
            using XmlReader reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
            // ReadElementContentAsString already moves to the next node, so only Read() when
            // nothing was consumed (otherwise consecutive <comment>s would be skipped).
            reader.MoveToContent();
            while (!reader.EOF)
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "comment")
                {
                    string lang = reader.XmlLang ?? string.Empty;
                    string text = reader.ReadElementContentAsString().Trim();
                    if (text.Length > 0)
                        comments.TryAdd(lang, text);
                    continue;
                }
                reader.Read();
            }
        }
        catch (XmlException)
        {
            return null;
        }

        foreach (string language in languages)
            if (comments.TryGetValue(language, out string? localized))
                return localized;
        return comments.GetValueOrDefault(string.Empty);
    }
}
