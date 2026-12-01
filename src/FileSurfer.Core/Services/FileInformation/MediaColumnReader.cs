using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;

namespace FileSurfer.Core.Services.FileInformation;

/// <summary>
/// What the Dimensions and Length columns show for a file: picture or video size in pixels
/// (0 when none) and play length (<see cref="TimeSpan.Zero"/> when none).
/// </summary>
public readonly record struct MediaInfo(int Width, int Height, TimeSpan Length)
{
    public static readonly MediaInfo None = new(0, 0, TimeSpan.Zero);

    /// <summary>
    /// Gets Explorer's Dimensions text ("1920 x 1080"), or empty.
    /// </summary>
    public string DimensionsText => Width > 0 && Height > 0 ? $"{Width} x {Height}" : string.Empty;

    /// <summary>
    /// Gets Explorer's Length text ("00:03:25"), or empty.
    /// </summary>
    public string LengthText =>
        Length > TimeSpan.Zero
            ? $"{(int)Length.TotalHours:00}:{Length.Minutes:00}:{Length.Seconds:00}"
            : string.Empty;

    /// <summary>
    /// Gets the number of pixels, for sorting by dimensions.
    /// </summary>
    public long Pixels => (long)Width * Height;
}

/// <summary>
/// Reads picture dimensions and audio/video length from inside files (TagLib#), for the Details
/// view's Dimensions and Length columns. Results are cached by path and modification time.
/// </summary>
public static class MediaColumnReader
{
    private const int MaxCached = 20000;

    // Formats TagLib# reads that have dimensions or a length; other files aren't opened.
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        // pictures
        ".jpg", ".jpeg", ".jpe", ".png", ".gif", ".bmp", ".tif", ".tiff", ".webp",
        ".cr2", ".nef", ".dng", ".orf", ".pef", ".arw", ".rw2",
        // audio
        ".mp3", ".flac", ".ogg", ".oga", ".opus", ".m4a", ".aac", ".wav", ".wma", ".aif", ".aiff",
        ".ape", ".wv", ".mpc",
        // video
        ".mp4", ".m4v", ".mkv", ".webm", ".avi", ".mov", ".wmv", ".asf", ".mpg", ".mpeg", ".ogv",
    };

    private static readonly ConcurrentDictionary<string, (DateTime Modified, MediaInfo Info)> Cache =
        new(StringComparer.Ordinal);

    /// <summary>
    /// Gets whether the file is of a kind that can have dimensions or a length.
    /// </summary>
    public static bool MayHaveDetails(string path) => Extensions.Contains(Path.GetExtension(path));

    /// <summary>
    /// Gets the details read earlier, if the file hasn't changed since.
    /// </summary>
    public static bool TryGetCached(string path, DateTime modified, out MediaInfo info)
    {
        if (Cache.TryGetValue(path, out (DateTime Modified, MediaInfo Info) hit) && hit.Modified == modified)
        {
            info = hit.Info;
            return true;
        }
        info = MediaInfo.None;
        return false;
    }

    /// <summary>
    /// Reads the file's details (slow: opens the file). Unreadable files give
    /// <see cref="MediaInfo.None"/>.
    /// </summary>
    public static MediaInfo Read(string path, DateTime modified)
    {
        MediaInfo info = ReadUncached(path);
        if (Cache.Count >= MaxCached)
            Cache.Clear();
        Cache[path] = (modified, info);
        return info;
    }

    /// <summary>
    /// The Details pane's properties for a picture, song or video, as Explorer lists them
    /// (title, artists, album, length, dimensions…); empty when there are none.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ReadProperties(string path)
    {
        List<KeyValuePair<string, string>> props = [];
        if (!MayHaveDetails(path))
            return props;
        try
        {
            using TagLib.File file = TagLib.File.Create(path, TagLib.ReadStyle.Average);
            TagLib.Tag tag = file.Tag;
            TagLib.Properties? p = file.Properties;
            bool picture = p is { PhotoWidth: > 0 } && p.Duration == TimeSpan.Zero;

            void Add(string name, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    props.Add(new(name, value.Trim()));
            }

            Add("Title", tag.Title);
            if (picture)
            {
                Add("Authors", string.Join("; ", tag.Performers ?? []));
                if (tag is TagLib.Image.CombinedImageTag image)
                {
                    Add("Tags", string.Join("; ", image.Keywords ?? []));
                    if (image.Rating is > 0 and var stars)
                        Add("Rating", new string('\u2605', (int)Math.Min(5u, stars)));
                    Add("Date taken", image.DateTime?.ToString("g"));
                    Add("Camera model", image.Model);
                }
                Add("Comments", tag.Comment);
            }
            else
            {
                Add("Contributing artists", string.Join("; ", tag.Performers ?? []));
                Add("Album", tag.Album);
                Add("Album artist", string.Join("; ", tag.AlbumArtists ?? []));
                Add("Genre", string.Join("; ", tag.Genres ?? []));
                Add("Year", tag.Year > 0 ? tag.Year.ToString(System.Globalization.CultureInfo.CurrentCulture) : null);
                Add("#", tag.Track > 0 ? tag.Track.ToString(System.Globalization.CultureInfo.CurrentCulture) : null);
            }

            if (p is not null)
            {
                MediaInfo info = new(
                    p.PhotoWidth > 0 ? p.PhotoWidth : p.VideoWidth,
                    p.PhotoHeight > 0 ? p.PhotoHeight : p.VideoHeight,
                    p.Duration
                );
                Add("Length", info.LengthText);
                Add(picture ? "Dimensions" : "Frame size", info.DimensionsText);
                Add("Bit rate", p.AudioBitrate > 0 ? $"{p.AudioBitrate}kbps" : null);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Unsupported, corrupt or locked: nothing more to show.
        }
        return props;
    }

    private static MediaInfo ReadUncached(string path)
    {
        if (!MayHaveDetails(path))
            return MediaInfo.None;
        try
        {
            using TagLib.File file = TagLib.File.Create(path, TagLib.ReadStyle.Average);
            TagLib.Properties? p = file.Properties;
            if (p is null)
                return MediaInfo.None;
            int width = p.PhotoWidth > 0 ? p.PhotoWidth : p.VideoWidth;
            int height = p.PhotoHeight > 0 ? p.PhotoHeight : p.VideoHeight;
            return new MediaInfo(width, height, p.Duration);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Unsupported, corrupt or locked: the columns stay blank, as in Explorer.
            return MediaInfo.None;
        }
    }
}
