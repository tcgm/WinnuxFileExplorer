using System;
using System.Collections.Generic;
using System.Linq;

namespace FileSurfer.Core.ViewModels;

public record BreadcrumbSegment(string Name, string FullPath, int Index, bool HasChevron = true)
{
    public bool IsNotFirst => Index > 0;

    /// <summary>
    /// Puts "This PC" in front of a local path's segments, as Explorer's address bar does
    /// ("This PC › C:\ › Users"), so This PC can be reached from it. A network share's path
    /// (<c>\\server\share</c>) isn't on This PC and is left as it is.
    /// </summary>
    public static IReadOnlyList<BreadcrumbSegment> WithThisPc(IReadOnlyList<BreadcrumbSegment> segments, string thisPc)
    {
        if (segments.Count == 0 || segments[0].FullPath.StartsWith(@"\\", StringComparison.Ordinal))
            return segments;
        return [new BreadcrumbSegment(thisPc, thisPc, 0), .. segments.Select(s => s with { Index = s.Index + 1 })];
    }

    /// <summary>
    /// Splits a local path into the address bar's segments: "/" then each folder on Linux;
    /// "C:\" then each folder on Windows; and for a network path "\\server\share" as the first
    /// segment (a bare server can't be listed), then each folder.
    /// </summary>
    public static IReadOnlyList<BreadcrumbSegment> FromPath(string path)
    {
        List<BreadcrumbSegment> segments = [];
        if (string.IsNullOrEmpty(path))
            return segments;

        if (path.StartsWith('/'))
        {
            segments.Add(new BreadcrumbSegment("/", "/", 0));
            string cumulative = "/";
            foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                cumulative += (cumulative == "/" ? "" : "/") + part;
                segments.Add(new BreadcrumbSegment(part, cumulative, segments.Count));
            }
            return segments;
        }

        bool unc = path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal);
        string[] parts = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || (unc && parts.Length < 2))
            return segments;

        int first = unc ? 2 : 1;
        string root = unc ? $@"\\{parts[0]}\{parts[1]}\" : parts[0] + "\\";
        // "C:\" keeps its backslash; a share shows as "\\server\share".
        segments.Add(new BreadcrumbSegment(unc ? root.TrimEnd('\\') : root, root, 0));
        string rootPath = root;
        for (int i = first; i < parts.Length; i++)
        {
            rootPath = rootPath.TrimEnd('\\') + "\\" + parts[i];
            segments.Add(new BreadcrumbSegment(parts[i], rootPath, segments.Count));
        }
        return segments;
    }
}
