using System.Collections.Generic;

namespace FileSurfer.Core;

/// <summary>
/// Launches that show one of Explorer's sheets for another program, with no folder window:
/// <c>winnuxexplorer --properties PATH...</c> (the Start menu's "Properties") and
/// <c>winnuxexplorer --open-with PATH</c> (its "Open with › Choose another app").
/// </summary>
public static class SheetArgs
{
    public const string Properties = "--properties";
    public const string OpenWith = "--open-with";

    /// <summary>
    /// Whether <paramref name="args"/> ask for a sheet: the flag first, then at least one path.
    /// </summary>
    public static bool Is(IReadOnlyList<string>? args) =>
        args is { Count: >= 2 } && args[0] is Properties or OpenWith;
}
