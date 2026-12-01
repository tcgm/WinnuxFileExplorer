using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileSurfer.Core.Models;

/// <summary>
/// How a folder is displayed: view mode, sort, grouping and the Details columns (shown
/// columns, order and widths; <see langword="null"/> in views saved before they were kept).
/// </summary>
public sealed record FolderView(
    DisplayMode View,
    SortBy Sort,
    bool SortReversed,
    GroupBy Group,
    DetailsColumns? Columns = null
);

/// <summary>
/// Explorer's "Remember each folder's view settings": the view of each folder the user changed,
/// plus the defaults set by "Apply to Folders".
/// </summary>
public sealed class FolderViewStore
{
    /// <summary>
    /// The most folders remembered; the least recently used are forgotten first.
    /// </summary>
    public const int MaxFolders = 2000;

    private readonly Dictionary<string, Entry> _folders;
    private long _clock;

    /// <summary>
    /// Gets or sets the view for folders without their own ("Apply to Folders" sets this).
    /// </summary>
    public FolderView? Defaults { get; set; }

    private sealed record Entry(FolderView View, long LastUsed);

    /// <summary>
    /// Creates an empty store.
    /// </summary>
    public FolderViewStore()
        : this(null, []) { }

    private FolderViewStore(FolderView? defaults, IEnumerable<KeyValuePair<string, FolderView>> folders)
    {
        Defaults = defaults;
        _folders = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach ((string key, FolderView view) in folders)
            _folders[key] = new Entry(view, ++_clock);
    }

    /// <summary>
    /// Gets the number of folders with their own view.
    /// </summary>
    public int Count => _folders.Count;

    /// <summary>
    /// Gets the folder's own view, or <see langword="null"/>.
    /// </summary>
    public FolderView? Get(string folderKey)
    {
        if (!_folders.TryGetValue(folderKey, out Entry? entry))
            return null;

        _folders[folderKey] = entry with { LastUsed = ++_clock };
        return entry.View;
    }

    /// <summary>
    /// Remembers <paramref name="view"/> for the folder.
    /// </summary>
    public void Set(string folderKey, FolderView view)
    {
        _folders[folderKey] = new Entry(view, ++_clock);
        if (_folders.Count <= MaxFolders)
            return;

        foreach (string stale in _folders.OrderBy(kv => kv.Value.LastUsed).Take(_folders.Count - MaxFolders).Select(kv => kv.Key).ToList())
            _folders.Remove(stale);
    }

    /// <summary>
    /// Explorer's "Apply to Folders": <paramref name="view"/> becomes the default and every
    /// folder's own view is forgotten.
    /// </summary>
    public void ApplyToAllFolders(FolderView view)
    {
        Defaults = view;
        _folders.Clear();
    }

    private sealed class Persisted
    {
        [JsonPropertyName("defaults")]
        public FolderView? Defaults { get; set; }

        [JsonPropertyName("folders")]
        public Dictionary<string, FolderView>? Folders { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// Serializes the store (most recently used last).
    /// </summary>
    public string ToJson() =>
        JsonSerializer.Serialize(
            new Persisted
            {
                Defaults = Defaults,
                Folders = _folders
                    .OrderBy(kv => kv.Value.LastUsed)
                    .ToDictionary(kv => kv.Key, kv => kv.Value.View),
            },
            JsonOptions
        );

    /// <summary>
    /// Parses JSON from <see cref="ToJson"/>; malformed input yields an empty store.
    /// </summary>
    public static FolderViewStore FromJson(string json)
    {
        try
        {
            Persisted? data = JsonSerializer.Deserialize<Persisted>(json, JsonOptions);
            return new FolderViewStore(data?.Defaults, data?.Folders ?? []);
        }
        catch (JsonException)
        {
            return new FolderViewStore();
        }
    }
}
