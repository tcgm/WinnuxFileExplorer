using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace FileSurfer.Linux.Models.FileInformation;

/// <summary>
/// The freedesktop.org thumbnail cache (https://specifications.freedesktop.org/thumbnail-spec/),
/// shared with GNOME, KDE and other apps: <c>$XDG_CACHE_HOME/thumbnails/{normal,large,x-large,
/// xx-large}/MD5(file URI).png</c>, each PNG tagged with <c>Thumb::URI</c> and
/// <c>Thumb::MTime</c> so stale thumbnails are recognized.
/// </summary>
public sealed class FreedesktopThumbnails
{
    private static readonly (string Dir, int Size)[] Sizes =
    [
        ("normal", 128),
        ("large", 256),
        ("x-large", 512),
        ("xx-large", 1024),
    ];

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly string _cacheRoot;

    public FreedesktopThumbnails(string cacheRoot) => _cacheRoot = cacheRoot;

    /// <summary>
    /// Gets the cache for the current user (<c>$XDG_CACHE_HOME/thumbnails</c>).
    /// </summary>
    public static FreedesktopThumbnails ForCurrentUser()
    {
        string? cacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (string.IsNullOrWhiteSpace(cacheHome) || !Path.IsPathRooted(cacheHome))
            cacheHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        return new FreedesktopThumbnails(Path.Combine(cacheHome, "thumbnails"));
    }

    /// <summary>
    /// Gets the size class that holds thumbnails of at least <paramref name="size"/> pixels.
    /// </summary>
    public static (string Dir, int Size) SizeClassFor(int size)
    {
        foreach ((string dir, int max) in Sizes)
            if (size <= max)
                return (dir, max);
        return Sizes[^1];
    }

    /// <summary>
    /// The file's URI as the spec (and GLib) writes it: <c>file://</c> plus the path with
    /// everything except unreserved characters and <c>!$&amp;'()*+,;=:@/</c> percent-encoded.
    /// </summary>
    public static string FileUri(string path)
    {
        StringBuilder uri = new("file://");
        foreach (byte b in Encoding.UTF8.GetBytes(path))
        {
            char c = (char)b;
            bool keep = b < 0x80 && (char.IsAsciiLetterOrDigit(c) || "-._~!$&'()*+,;=:@/".Contains(c));
            if (keep)
                uri.Append(c);
            else
                uri.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return uri.ToString();
    }

    /// <summary>
    /// Gets the cache file for <paramref name="uri"/> in a size class directory.
    /// </summary>
    public string CachePath(string uri, string sizeDir) =>
        Path.Combine(_cacheRoot, sizeDir, Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(uri))).ToLowerInvariant() + ".png");

    /// <summary>
    /// Returns a cached thumbnail (PNG bytes) of at least <paramref name="size"/> pixels for
    /// <paramref name="filePath"/>, if one exists and still matches the file's modification time.
    /// </summary>
    public byte[]? TryRead(string filePath, int size)
    {
        try
        {
            long mtime = UnixMTime(filePath);
            string uri = FileUri(filePath);
            int start = Array.FindIndex(Sizes, s => s.Size >= Math.Min(size, Sizes[^1].Size));
            for (int i = Math.Max(0, start); i < Sizes.Length; i++)
            {
                string cached = CachePath(uri, Sizes[i].Dir);
                if (!File.Exists(cached))
                    continue;

                byte[] png = File.ReadAllBytes(cached);
                if (Matches(png, uri, mtime))
                    return png;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No usable cache entry.
        }
        return null;
    }

    /// <summary>
    /// Stores <paramref name="png"/> (a thumbnail of at most <paramref name="size"/> pixels) for
    /// <paramref name="filePath"/>, tagged as the spec requires. Written to a temporary file and
    /// renamed, readable only by the user. Failures are ignored: the cache is an optimization.
    /// </summary>
    public void Write(string filePath, int size, byte[] png) => Store(filePath, SizeClassFor(size).Dir, png);

    private void Store(string filePath, string subDir, byte[] png)
    {
        try
        {
            string uri = FileUri(filePath);
            long mtime = UnixMTime(filePath);
            byte[] tagged = AddTextChunks(
                png,
                [("Thumb::URI", uri), ("Thumb::MTime", mtime.ToString(CultureInfo.InvariantCulture)), ("Software", "Winnux Explorer")]
            );

            string target = CachePath(uri, subDir);
            string dir = Path.GetDirectoryName(target)!;
            if (!Directory.Exists(dir))
            {
                // fail/ and fail/<app>/ are private too, as the spec asks of every cache directory.
                Stack<string> missing = new();
                for (string? d = dir; d is not null && d.Length > _cacheRoot.Length && !Directory.Exists(d); d = Path.GetDirectoryName(d))
                    missing.Push(d);
                foreach (string d in missing)
                {
                    Directory.CreateDirectory(d);
                    File.SetUnixFileMode(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            }

            string temp = Path.Combine(dir, $".winnux-{Guid.NewGuid():N}.png");
            File.WriteAllBytes(temp, tagged);
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temp, target, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Not cached; it will be generated again next time.
        }
    }

    /// <summary>
    /// The app directory under <c>fail/</c> where this app records files it couldn't thumbnail.
    /// </summary>
    public const string FailAppDir = "winnux-explorer";

    // GNOME's failures come from the same desktop thumbnailers we run, so they're honoured too.
    private static readonly string[] FailDirsRead = [FailAppDir, "gnome-thumbnail-factory"];

    // A 1x1 transparent PNG: the spec's failure marker only needs to carry the tags.
    private static readonly byte[] EmptyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="
    );

    /// <summary>
    /// Whether thumbnailing <paramref name="filePath"/> already failed at its current
    /// modification time (the spec's <c>fail/</c> directory), so it isn't tried again.
    /// </summary>
    public bool HasFailed(string filePath)
    {
        try
        {
            string uri = FileUri(filePath);
            long mtime = UnixMTime(filePath);
            foreach (string app in FailDirsRead)
            {
                string marker = CachePath(uri, Path.Combine("fail", app));
                if (File.Exists(marker) && Matches(File.ReadAllBytes(marker), uri, mtime))
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Treated as not failed.
        }
        return false;
    }

    /// <summary>
    /// Records that thumbnailing <paramref name="filePath"/> failed, in
    /// <c>fail/winnux-explorer/</c>; a later change to the file makes it eligible again.
    /// </summary>
    public void WriteFailure(string filePath) => Store(filePath, Path.Combine("fail", FailAppDir), EmptyPng);

    private static bool Matches(byte[] png, string uri, long mtime)
    {
        Dictionary<string, string> text = ReadTextChunks(png);
        return text.TryGetValue("Thumb::URI", out string? thumbUri)
            && thumbUri == uri
            && text.TryGetValue("Thumb::MTime", out string? thumbMTime)
            && long.TryParse(thumbMTime, NumberStyles.Integer, CultureInfo.InvariantCulture, out long cachedMTime)
            && cachedMTime == mtime;
    }

    private static long UnixMTime(string path) =>
        new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeSeconds();

    /// <summary>
    /// Reads the tEXt chunks of a PNG (keyword to text).
    /// </summary>
    public static Dictionary<string, string> ReadTextChunks(byte[] png)
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        if (png.Length < 8 || !png.AsSpan(0, 8).SequenceEqual(PngSignature))
            return result;

        int pos = 8;
        while (pos + 12 <= png.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(pos));
            if (length < 0 || pos + 12 + length > png.Length)
                break;

            string type = Encoding.ASCII.GetString(png, pos + 4, 4);
            if (type == "tEXt")
            {
                ReadOnlySpan<byte> data = png.AsSpan(pos + 8, length);
                int zero = data.IndexOf((byte)0);
                if (zero > 0)
                    result[Encoding.Latin1.GetString(data[..zero])] = Encoding.Latin1.GetString(data[(zero + 1)..]);
            }
            else if (type == "IEND")
                break;
            pos += 12 + length;
        }
        return result;
    }

    /// <summary>
    /// Inserts tEXt chunks right after the IHDR chunk of a PNG.
    /// </summary>
    public static byte[] AddTextChunks(byte[] png, IEnumerable<(string Key, string Value)> entries)
    {
        if (png.Length < 33 || !png.AsSpan(0, 8).SequenceEqual(PngSignature))
            throw new ArgumentException("Not a PNG.", nameof(png));

        int ihdrEnd = 8 + 12 + BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(8));
        using MemoryStream output = new();
        output.Write(png, 0, ihdrEnd);
        foreach ((string key, string value) in entries)
        {
            byte[] data = [.. Encoding.Latin1.GetBytes(key), 0, .. Encoding.Latin1.GetBytes(value)];
            byte[] typeAndData = [.. "tEXt"u8, .. data];
            Span<byte> header = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(header, data.Length);
            output.Write(header);
            output.Write(typeAndData);
            BinaryPrimitives.WriteUInt32BigEndian(header, Crc32(typeAndData));
            output.Write(header);
        }
        output.Write(png, ihdrEnd, png.Length - ihdrEnd);
        return output.ToArray();
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }
}
