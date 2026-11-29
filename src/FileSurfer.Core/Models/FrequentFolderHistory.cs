using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FileSurfer.Core.Models;

/// <summary>
/// Tracks visited local folders to offer Explorer's "Frequent folders" in Quick Access.
/// </summary>
/// <remarks>
/// Folders are ranked by visit count, decayed by how long ago the last visit was ("frecency"),
/// so a folder used heavily months ago drops below one used a few times this week.
/// </remarks>
public sealed class FrequentFolderHistory
{
    /// <summary>
    /// Maximum number of folders remembered; the lowest-ranked are forgotten first.
    /// </summary>
    public const int MaxEntries = 200;

    private readonly Dictionary<string, Entry> _entries;

    /// <summary>
    /// One remembered folder.
    /// </summary>
    public sealed record Entry(string Path, int Visits, DateTime LastVisitUtc);

    /// <summary>
    /// Creates an empty history.
    /// </summary>
    public FrequentFolderHistory()
        : this([]) { }

    private FrequentFolderHistory(IEnumerable<Entry> entries) =>
        _entries = entries
            .GroupBy(e => e.Path, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);

    /// <summary>
    /// Gets the number of remembered folders.
    /// </summary>
    public int Count => _entries.Count;

    /// <summary>
    /// Records a visit to <paramref name="path"/> at <paramref name="nowUtc"/>.
    /// </summary>
    public void Record(string path, DateTime nowUtc)
    {
        _entries[path] = _entries.TryGetValue(path, out Entry? entry)
            ? entry with { Visits = entry.Visits + 1, LastVisitUtc = nowUtc }
            : new Entry(path, 1, nowUtc);

        if (_entries.Count > MaxEntries)
            foreach (Entry stale in Ranked(nowUtc).Skip(MaxEntries).ToList())
                _entries.Remove(stale.Path);
    }

    /// <summary>
    /// Forgets <paramref name="path"/> ("Remove from Quick access").
    /// </summary>
    public bool Remove(string path) => _entries.Remove(path);

    /// <summary>
    /// Forgets everything ("Clear File Explorer history").
    /// </summary>
    public void Clear() => _entries.Clear();

    /// <summary>
    /// Returns up to <paramref name="count"/> folders by rank, skipping excluded ones (e.g. pinned)
    /// and ones that no longer exist.
    /// </summary>
    public IReadOnlyList<string> Top(
        int count,
        DateTime nowUtc,
        Func<string, bool> isExcluded,
        Func<string, bool> exists
    ) =>
        Ranked(nowUtc)
            .Select(e => e.Path)
            .Where(p => !isExcluded(p) && exists(p))
            .Take(count)
            .ToList();

    private IEnumerable<Entry> Ranked(DateTime nowUtc) =>
        _entries
            .Values.OrderByDescending(e => Score(e, nowUtc))
            .ThenByDescending(e => e.LastVisitUtc);

    /// <summary>
    /// Visits divided by a factor that grows by one for every week since the last visit.
    /// </summary>
    public static double Score(Entry entry, DateTime nowUtc)
    {
        double weeks = Math.Max(0, (nowUtc - entry.LastVisitUtc).TotalDays) / 7;
        return entry.Visits / (1 + weeks);
    }

    /// <summary>
    /// Serializes the history to JSON.
    /// </summary>
    public string ToJson() => JsonSerializer.Serialize(_entries.Values.ToList());

    /// <summary>
    /// Parses JSON produced by <see cref="ToJson"/>; malformed input yields an empty history.
    /// </summary>
    public static FrequentFolderHistory FromJson(string json)
    {
        try
        {
            List<Entry>? entries = JsonSerializer.Deserialize<List<Entry>>(json);
            return new FrequentFolderHistory(
                (entries ?? []).Where(e => !string.IsNullOrEmpty(e.Path) && e.Visits > 0)
            );
        }
        catch (JsonException)
        {
            return new FrequentFolderHistory();
        }
    }
}
