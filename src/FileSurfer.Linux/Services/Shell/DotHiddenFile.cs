using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// The <c>.hidden</c> file GNOME Files, Dolphin, Nemo, Caja and Thunar read: one name per line
/// of the folder's entries to hide. Hiding an item this way leaves its name alone.
/// </summary>
public sealed class DotHiddenFile : IHiddenItems
{
    public const string FileName = ".hidden";

    private static readonly ConcurrentDictionary<string, (DateTime Stamp, HashSet<string> Names)> Cache = new();

    /// <summary>
    /// Gets whether <paramref name="name"/> is listed in <paramref name="dir"/>'s .hidden file.
    /// </summary>
    public static bool IsListed(string dir, string name) => Names(dir).Contains(name);

    private static HashSet<string> Names(string dir)
    {
        string file = Path.Combine(dir, FileName);
        DateTime stamp;
        try
        {
            stamp = File.GetLastWriteTimeUtc(file); // a fixed 1601 date when there is none
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
        if (Cache.TryGetValue(dir, out var cached) && cached.Stamp == stamp)
            return cached.Names;

        HashSet<string> names = Parse(TryRead(file));
        Cache[dir] = (stamp, names);
        return names;
    }

    private static string TryRead(string file)
    {
        try
        {
            return File.Exists(file) ? File.ReadAllText(file) : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    public static HashSet<string> Parse(string text) =>
        text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The new .hidden contents after hiding or showing <paramref name="names"/>, keeping the
    /// other lines in their order.
    /// </summary>
    public static string Update(string text, IEnumerable<string> names, bool hidden)
    {
        List<string> lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        foreach (string name in names)
        {
            if (hidden && !lines.Contains(name))
                lines.Add(name);
            else if (!hidden)
                lines.RemoveAll(l => l == name);
        }
        return lines.Count == 0 ? string.Empty : string.Join('\n', lines) + "\n";
    }

    public IResult SetHidden(IReadOnlyList<string> paths, bool hidden)
    {
        Result result = Result.Ok();
        foreach (IGrouping<string, string> folder in paths.GroupBy(p => Path.GetDirectoryName(p.TrimEnd('/')) ?? "/"))
        {
            string file = Path.Combine(folder.Key, FileName);
            try
            {
                string updated = Update(TryRead(file), folder.Select(p => Path.GetFileName(p.TrimEnd('/'))), hidden);
                if (updated.Length == 0)
                    File.Delete(file);
                else
                    File.WriteAllText(file, updated);
                Cache.TryRemove(folder.Key, out _);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.MergeResult(SimpleResult.Error($"\"{folder.Key}\": {ex.Message}"));
            }
        }
        return result;
    }
}
