using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using SkiaSharp;

namespace FileSurfer.Core.Models;

/// <summary>
/// The Properties sheet's Details tab: what Explorer shows for pictures (dimensions), music
/// (title, artist, album, length, bit rate) and videos (length, frame size, frame rate).
/// Pictures are read with SkiaSharp; audio and video with <c>ffprobe</c> when it is installed.
/// </summary>
public static class MediaDetails
{
    public sealed record Property(string Name, string Value);

    /// <summary>
    /// Reads the details of <paramref name="path"/>; empty when there's nothing to show.
    /// </summary>
    public static IReadOnlyList<Property> Read(string path, CancellationToken ct)
    {
        List<Property> props = [];
        if (ImageProperties(path) is { Count: > 0 } image)
            return image;
        if (RunFfprobe(path, ct) is { } json)
            props.AddRange(FromFfprobe(json));
        return props;
    }

    private static List<Property> ImageProperties(string path)
    {
        try
        {
            using SKCodec? codec = SKCodec.Create(path);
            if (codec is null)
                return [];
            SKImageInfo info = codec.Info;
            bool sideways = codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
            int w = sideways ? info.Height : info.Width;
            int h = sideways ? info.Width : info.Height;
            return
            [
                new("Dimensions", $"{w} x {h}"),
                new("Width", $"{w} pixels"),
                new("Height", $"{h} pixels"),
                new("Format", codec.EncodedFormat.ToString().ToUpperInvariant()),
            ];
        }
        catch
        {
            return [];
        }
    }

    private static string? RunFfprobe(string path, CancellationToken ct)
    {
        try
        {
            ProcessStartInfo psi = new("ffprobe")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (string arg in new[] { "-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", path })
                psi.ArgumentList.Add(arg);
            using Process process = Process.Start(psi)!;
            string output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(10_000))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }
            ct.ThrowIfCancellationRequested();
            return process.ExitCode == 0 ? output : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null; // no ffprobe, or not a media file
        }
    }

    /// <summary>
    /// Explorer-style details from ffprobe's <c>-show_format -show_streams</c> JSON.
    /// </summary>
    public static IReadOnlyList<Property> FromFfprobe(string json)
    {
        List<Property> props = [];
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        JsonElement? video = null, audio = null;
        if (root.TryGetProperty("streams", out JsonElement streams))
            foreach (JsonElement s in streams.EnumerateArray())
            {
                string? type = Str(s, "codec_type");
                // Album art comes as a one-frame video stream; it isn't a video.
                bool cover = s.TryGetProperty("disposition", out JsonElement d) && d.TryGetProperty("attached_pic", out JsonElement a) && a.GetInt32() == 1;
                if (type == "video" && !cover)
                    video ??= s;
                else if (type == "audio")
                    audio ??= s;
            }
        if (video is null && audio is null)
            return props;

        if (root.TryGetProperty("format", out JsonElement format))
        {
            if (format.TryGetProperty("tags", out JsonElement tags))
            {
                Add(props, "Title", Tag(tags, "title"));
                Add(props, "Contributing artists", Tag(tags, "artist"));
                Add(props, "Album", Tag(tags, "album"));
                Add(props, "Year", Tag(tags, "date") is { Length: >= 4 } date ? date[..4] : null);
                Add(props, "#", Tag(tags, "track")?.Split('/')[0]);
                Add(props, "Genre", Tag(tags, "genre"));
            }
            if (double.TryParse(Str(format, "duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
                props.Add(new("Length", TimeSpan.FromSeconds(Math.Round(seconds)).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"mm\:ss")));
            if (long.TryParse(Str(format, "bit_rate"), out long bitRate))
                props.Add(new(video is null ? "Bit rate" : "Total bitrate", $"{bitRate / 1000}kbps"));
        }

        if (video is { } v)
        {
            if (v.TryGetProperty("width", out JsonElement w) && v.TryGetProperty("height", out JsonElement h))
            {
                props.Add(new("Frame width", w.GetInt32().ToString(CultureInfo.CurrentCulture)));
                props.Add(new("Frame height", h.GetInt32().ToString(CultureInfo.CurrentCulture)));
            }
            if (Str(v, "avg_frame_rate") is { } rate && rate.Split('/') is [var num, var den]
                && double.TryParse(num, CultureInfo.InvariantCulture, out double n) && double.TryParse(den, CultureInfo.InvariantCulture, out double dn) && dn > 0)
                props.Add(new("Frame rate", $"{n / dn:0.##} frames/second"));
        }
        if (audio is { } au)
        {
            if (int.TryParse(Str(au, "channels"), out int channels) || au.TryGetProperty("channels", out JsonElement ch) && ch.TryGetInt32(out channels))
                props.Add(new("Channels", channels switch { 1 => "1 (mono)", 2 => "2 (stereo)", _ => channels.ToString(CultureInfo.CurrentCulture) }));
            if (int.TryParse(Str(au, "sample_rate"), out int sampleRate))
                props.Add(new("Audio sample rate", $"{sampleRate / 1000.0:0.###} kHz"));
        }
        return props;
    }

    private static void Add(List<Property> props, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            props.Add(new(name, value.Trim()));
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString() : null;

    // Tag names vary in case between containers (TITLE in Matroska, title in MP3).
    private static string? Tag(JsonElement tags, string name) =>
        tags.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) is { Value.ValueKind: JsonValueKind.String } p
            ? p.Value.GetString()
            : null;
}
