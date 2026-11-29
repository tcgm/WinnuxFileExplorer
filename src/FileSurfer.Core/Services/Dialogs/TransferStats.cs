using System;
using System.Collections.Generic;

namespace FileSurfer.Core.Services.Dialogs;

/// <summary>
/// Turns periodic (time, bytes done) samples into the numbers Explorer's progress dialog shows:
/// current speed over a short sliding window, time remaining and a speed history for the graph.
/// </summary>
public sealed class TransferStats
{
    /// <summary>
    /// How far back the speed is averaged over.
    /// </summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(3);

    private readonly Queue<(TimeSpan Time, long Bytes)> _recent = new();
    private readonly List<(double Fraction, double Speed)> _history = new();

    /// <summary>
    /// Gets the current speed in bytes per second, or 0 until there are two samples.
    /// </summary>
    public double BytesPerSecond { get; private set; }

    /// <summary>
    /// Gets the estimated time remaining, or <see langword="null"/> while it can't be estimated.
    /// </summary>
    public TimeSpan? TimeRemaining { get; private set; }

    /// <summary>
    /// Gets the (progress fraction, speed) history, in order, for the speed graph.
    /// </summary>
    public IReadOnlyList<(double Fraction, double Speed)> History => _history;

    /// <summary>
    /// Records a sample. <paramref name="time"/> must not go backwards. Time spent paused should
    /// not be fed in (call <see cref="Reset"/> on resume), or it would drag the speed down.
    /// </summary>
    public void Add(TimeSpan time, long doneBytes, long totalBytes)
    {
        _recent.Enqueue((time, doneBytes));
        while (_recent.Count > 2 && time - _recent.Peek().Time > Window)
            _recent.Dequeue();

        (TimeSpan firstTime, long firstBytes) = _recent.Peek();
        double seconds = (time - firstTime).TotalSeconds;
        if (seconds <= 0)
            return;

        BytesPerSecond = Math.Max(0, (doneBytes - firstBytes) / seconds);
        long remaining = Math.Max(0, totalBytes - doneBytes);
        TimeRemaining = BytesPerSecond > 0 ? TimeSpan.FromSeconds(remaining / BytesPerSecond) : null;

        double fraction = totalBytes > 0 ? Math.Clamp((double)doneBytes / totalBytes, 0, 1) : 0;
        _history.Add((fraction, BytesPerSecond));
    }

    /// <summary>
    /// Forgets the sliding window (after a pause); the graph history is kept.
    /// </summary>
    public void Reset()
    {
        _recent.Clear();
        TimeRemaining = null;
        BytesPerSecond = 0;
    }

    /// <summary>
    /// Formats a speed the way Explorer does ("45.3 MB/s").
    /// </summary>
    public static string FormatSpeed(double bytesPerSecond) => FormatBytes(bytesPerSecond) + "/s";

    /// <summary>
    /// Formats a byte count with one decimal above KB ("1.2 GB", "512 bytes").
    /// </summary>
    public static string FormatBytes(double bytes)
    {
        string[] units = ["KB", "MB", "GB", "TB"];
        if (bytes < 1024)
            return $"{bytes:0} bytes";

        double value = bytes;
        foreach (string unit in units)
        {
            value /= 1024;
            if (value < 1024 || unit == units[^1])
                return value < 100 ? $"{value:0.#} {unit}" : $"{value:0} {unit}";
        }
        return $"{value:0} TB";
    }

    /// <summary>
    /// Formats the time remaining the way Explorer does: "About 5 seconds", "About 2 minutes",
    /// "About 1 hour and 5 minutes"; "Calculating..." when unknown.
    /// </summary>
    public static string FormatTimeRemaining(TimeSpan? remaining)
    {
        if (remaining is not { } t)
            return "Calculating...";

        if (t.TotalSeconds < 60)
        {
            int seconds = Math.Max(1, (int)Math.Ceiling(t.TotalSeconds / 5) * 5);
            return seconds >= 60 ? "About 1 minute" : $"About {seconds} seconds";
        }
        if (t.TotalMinutes < 60)
        {
            int minutes = (int)Math.Round(t.TotalMinutes, MidpointRounding.AwayFromZero);
            return minutes == 1 ? "About 1 minute" : $"About {minutes} minutes";
        }

        int hours = (int)t.TotalHours;
        int rest = t.Minutes;
        string h = hours == 1 ? "1 hour" : $"{hours} hours";
        return rest == 0 ? $"About {h}" : $"About {h} and {rest} minute{(rest == 1 ? "" : "s")}";
    }
}
