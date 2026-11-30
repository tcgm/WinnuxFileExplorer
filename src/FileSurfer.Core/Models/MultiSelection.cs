using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileSurfer.Core.Models;

/// <summary>
/// What Explorer's Properties sheet says about several items: "3 files, 1 folder", the type
/// ("All of type Text Document" or "Multiple types") and the location ("All in Documents" or
/// "Various locations").
/// </summary>
public sealed record MultiSelection(string Header, string Type, string Location, string Title)
{
    /// <param name="items">(path, isDirectory, type name) of each selected item.</param>
    public static MultiSelection Describe(IReadOnlyList<(string Path, bool IsDirectory, string Type)> items)
    {
        int folders = items.Count(i => i.IsDirectory);
        int files = items.Count - folders;
        string header = string.Join(
            ", ",
            new[] { Count(files, "file"), Count(folders, "folder") }.Where(s => s.Length > 0)
        );

        string[] types = items.Select(i => i.Type).Distinct(StringComparer.CurrentCultureIgnoreCase).ToArray();
        string type = types.Length == 1 ? $"All of type {types[0]}" : "Multiple types";

        string[] parents = items
            .Select(i => Path.GetDirectoryName(i.Path.TrimEnd('/', '\\')) ?? i.Path)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        string location = parents.Length == 1 ? $"All in {parents[0]}" : "Various locations";

        // The window title lists the names, as Explorer does ("a.txt, b.txt, ... Properties").
        string[] names = items.Select(i => Path.GetFileName(i.Path.TrimEnd('/', '\\'))).ToArray();
        string title = string.Join(", ", names.Take(3)) + (names.Length > 3 ? ", ..." : string.Empty);

        return new MultiSelection(header, type, location, title);
    }

    private static string Count(int n, string noun) =>
        n switch
        {
            0 => string.Empty,
            1 => $"1 {noun}",
            _ => $"{n:N0} {noun}s",
        };
}
