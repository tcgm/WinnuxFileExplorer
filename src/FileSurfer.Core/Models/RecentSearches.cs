using System;
using System.Collections.Generic;
using System.Linq;

namespace FileSurfer.Core.Models;

/// <summary>
/// The Search tab's Recent searches: newest first, no duplicates, at most <see cref="Max"/>.
/// </summary>
public static class RecentSearches
{
    public const int Max = 10;

    /// <summary>
    /// Returns <paramref name="list"/> with <paramref name="query"/> first. With
    /// <paramref name="refining"/> (the same search session, e.g. typing on as search-as-you-type
    /// runs), a query that extends or shortens the newest entry replaces it instead of piling up
    /// "r", "re", "rep"... entries.
    /// </summary>
    public static List<string> Add(IEnumerable<string> list, string query, bool refining)
    {
        string q = query.Trim();
        List<string> items = list.ToList();
        if (q.Length == 0)
            return items;

        if (refining && items.Count > 0
            && (q.StartsWith(items[0], StringComparison.OrdinalIgnoreCase) || items[0].StartsWith(q, StringComparison.OrdinalIgnoreCase)))
            items.RemoveAt(0);
        items.RemoveAll(s => string.Equals(s, q, StringComparison.OrdinalIgnoreCase));
        items.Insert(0, q);
        if (items.Count > Max)
            items.RemoveRange(Max, items.Count - Max);
        return items;
    }
}
