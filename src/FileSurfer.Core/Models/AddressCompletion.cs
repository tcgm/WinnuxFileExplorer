using System;
using System.Collections.Generic;
using System.Linq;

namespace FileSurfer.Core.Models;

/// <summary>
/// The address bar's suggestions, as Explorer gives them: the subfolders of the folder typed so
/// far that start with what follows the last separator, then recent locations that start with
/// the whole text. With nothing typed (or F4), the recent locations.
/// </summary>
public static class AddressCompletion
{
    /// <param name="typed">The address box text.</param>
    /// <param name="recent">Recently visited locations, most recent first.</param>
    /// <param name="listDirs">The names of a folder's subfolders (empty when it can't be read).</param>
    /// <param name="separators">The path separators of the platform.</param>
    public static IReadOnlyList<string> Suggest(
        string typed,
        IEnumerable<string> recent,
        Func<string, IEnumerable<string>> listDirs,
        char[] separators,
        int max = 12
    )
    {
        if (string.IsNullOrWhiteSpace(typed))
            return recent.Take(max).ToList();

        List<string> result = [];
        int last = typed.LastIndexOfAny(separators);
        if (last >= 0)
        {
            string parent = typed[..(last + 1)];
            string prefix = typed[(last + 1)..];
            bool showDotFolders = prefix.StartsWith('.');
            result.AddRange(
                listDirs(parent)
                    .Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .Where(name => showDotFolders || !name.StartsWith('.'))
                    .Order(StringComparer.CurrentCultureIgnoreCase)
                    .Select(name => parent + name)
            );
        }

        foreach (string r in recent)
            if (
                r.StartsWith(typed, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(r, typed, StringComparison.OrdinalIgnoreCase)
                && !result.Contains(r, StringComparer.OrdinalIgnoreCase)
            )
                result.Add(r);

        return result.Take(max).ToList();
    }
}
