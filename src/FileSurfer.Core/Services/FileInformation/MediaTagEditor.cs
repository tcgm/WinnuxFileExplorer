using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileSurfer.Core.Models;

namespace FileSurfer.Core.Services.FileInformation;

/// <summary>
/// A property the Details pane lets the user edit, as Explorer does (title, artists, tags…).
/// </summary>
public sealed record EditableTag(string Key, string Label, string Value);

/// <summary>
/// Reads and writes the editable properties of pictures, music and videos (TagLib#).
/// Several values (artists, tags, genres) are separated by "; ", as in Explorer.
/// </summary>
public static class MediaTagEditor
{
    // Formats whose tags TagLib# writes reliably.
    private static readonly HashSet<string> Writable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".ogg", ".oga", ".opus", ".m4a", ".mp4", ".m4v", ".wma", ".jpg", ".jpeg",
    };

    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg" };

    /// <summary>
    /// Gets whether the file's properties can be edited.
    /// </summary>
    public static bool CanEdit(string path) => Writable.Contains(Path.GetExtension(path));

    private static bool IsPicture(string path) => Pictures.Contains(Path.GetExtension(path));

    /// <summary>
    /// Gets the labels of the editable properties for the file's kind (shown as text boxes
    /// instead of read-only lines).
    /// </summary>
    public static IReadOnlyList<(string Key, string Label)> Fields(string path) =>
        IsPicture(path)
            ? [("Title", "Title"), ("Authors", "Authors"), ("Tags", "Tags"), ("Comments", "Comments")]
            : [
                ("Title", "Title"),
                ("Artists", "Contributing artists"),
                ("Album", "Album"),
                ("AlbumArtist", "Album artist"),
                ("Genre", "Genre"),
                ("Year", "Year"),
                ("Track", "#"),
            ];

    /// <summary>
    /// Reads the editable properties; empty when the file can't be edited or read.
    /// </summary>
    public static IReadOnlyList<EditableTag> Read(string path)
    {
        if (!CanEdit(path))
            return [];
        try
        {
            using TagLib.File file = TagLib.File.Create(path, TagLib.ReadStyle.Average);
            TagLib.Tag tag = file.Tag;
            return Fields(path).Select(f => new EditableTag(f.Key, f.Label, Get(tag, f.Key))).ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return [];
        }
    }

    /// <summary>
    /// Writes <paramref name="changes"/> (key to new value; empty clears) into the file.
    /// </summary>
    public static SimpleResult Write(string path, IReadOnlyDictionary<string, string> changes)
    {
        if (!CanEdit(path))
            return SimpleResult.Error($"The properties of \"{Path.GetFileName(path)}\" can't be changed.");
        try
        {
            using TagLib.File file = TagLib.File.Create(path, TagLib.ReadStyle.Average);
            if (file is TagLib.Image.File image)
                image.EnsureAvailableTags();
            foreach ((string key, string value) in changes)
                if (!Set(file.Tag, key, value.Trim()))
                    return SimpleResult.Error($"\"{value}\" isn't a valid {key.ToLowerInvariant()}.");
            file.Save();
            return SimpleResult.Ok();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return SimpleResult.Error($"Couldn't save the properties of \"{Path.GetFileName(path)}\": {ex.Message}");
        }
    }

    private static string Join(string[]? values) => string.Join("; ", values ?? []);

    private static string[] Split(string value) =>
        value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static string Get(TagLib.Tag tag, string key) =>
        key switch
        {
            "Title" => tag.Title ?? string.Empty,
            "Authors" or "Artists" => Join(tag.Performers),
            "Tags" => tag is TagLib.Image.CombinedImageTag image ? Join(image.Keywords) : string.Empty,
            "Comments" => tag.Comment ?? string.Empty,
            "Album" => tag.Album ?? string.Empty,
            "AlbumArtist" => Join(tag.AlbumArtists),
            "Genre" => Join(tag.Genres),
            "Year" => tag.Year > 0 ? tag.Year.ToString(CultureInfo.InvariantCulture) : string.Empty,
            "Track" => tag.Track > 0 ? tag.Track.ToString(CultureInfo.InvariantCulture) : string.Empty,
            _ => string.Empty,
        };

    private static bool Set(TagLib.Tag tag, string key, string value)
    {
        string? text = value.Length == 0 ? null : value;
        switch (key)
        {
            case "Title":
                tag.Title = text;
                return true;
            case "Authors":
            case "Artists":
                tag.Performers = Split(value);
                return true;
            case "Tags":
                if (tag is TagLib.Image.CombinedImageTag image)
                    image.Keywords = Split(value);
                return true;
            case "Comments":
                tag.Comment = text;
                return true;
            case "Album":
                tag.Album = text;
                return true;
            case "AlbumArtist":
                tag.AlbumArtists = Split(value);
                return true;
            case "Genre":
                tag.Genres = Split(value);
                return true;
            case "Year":
            case "Track":
                uint number = 0;
                if (text is not null && !uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number))
                    return false;
                if (key == "Year")
                    tag.Year = number;
                else
                    tag.Track = number;
                return true;
            default:
                return true;
        }
    }
}
