using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace FileSurfer.Linux.Models.FileInformation;

/// <summary>
/// The desktop's recently used files: <c>~/.local/share/recently-used.xbel</c>, which GTK, GNOME
/// and KDE apps (and file managers) add to when a file is opened or saved.
/// </summary>
public static class RecentlyUsed
{
    public static string DefaultPath =>
        Path.Combine(
            Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } data
                ? data
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share"),
            "recently-used.xbel"
        );

    /// <summary>
    /// The local files in an xbel document, most recently used first.
    /// </summary>
    public static IReadOnlyList<string> Parse(string xbel)
    {
        XDocument doc;
        try
        {
            doc = XDocument.Parse(xbel);
        }
        catch (XmlException)
        {
            return [];
        }

        return doc
            .Descendants("bookmark")
            .Select(b =>
            {
                string? href = (string?)b.Attribute("href");
                DateTime used = new[] { "visited", "modified", "added" }
                    .Select(a => DateTime.TryParse((string?)b.Attribute(a), null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime t) ? t : DateTime.MinValue)
                    .Max();
                return (Path: LocalPath(href), Used: used);
            })
            .Where(x => x.Path is not null)
            .OrderByDescending(x => x.Used)
            .Select(x => x.Path!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static string? LocalPath(string? href) =>
        href is not null && Uri.TryCreate(href, UriKind.Absolute, out Uri? uri) && uri.IsFile ? uri.LocalPath : null;

    /// <summary>
    /// The recent files that still exist, most recent first.
    /// </summary>
    public static IEnumerable<string> Read(string? path = null)
    {
        try
        {
            string file = path ?? DefaultPath;
            return File.Exists(file) ? Parse(File.ReadAllText(file)).Where(File.Exists) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
