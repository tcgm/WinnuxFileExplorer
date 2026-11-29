using System;
using System.Collections.Generic;
using System.Linq;

namespace FileSurfer.Core.Models;

/// <summary>
/// The commands Explorer's Quick Access Toolbar can show, in the order it shows them.
/// </summary>
public enum QuickAccessCommand
{
    Undo,
    Redo,
    Delete,
    Properties,
    NewFolder,
    Rename,
}

/// <summary>
/// Reads and writes the Quick Access Toolbar's command list as stored in the settings
/// (<c>"Properties,NewFolder"</c>).
/// </summary>
public static class QuickAccessToolbar
{
    /// <summary>
    /// Explorer's default: Properties and New folder.
    /// </summary>
    public const string Default = "Properties,NewFolder";

    /// <summary>
    /// Gets the menu text of a command.
    /// </summary>
    public static string Label(QuickAccessCommand command) =>
        command switch
        {
            QuickAccessCommand.NewFolder => "New folder",
            _ => command.ToString(),
        };

    /// <summary>
    /// Parses a stored list. Unknown names and duplicates are ignored; the result is in toolbar
    /// order, whatever the stored order.
    /// </summary>
    public static IReadOnlyList<QuickAccessCommand> Parse(string? stored)
    {
        HashSet<QuickAccessCommand> commands = new();
        foreach (string name in (stored ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Enum.TryParse(name, ignoreCase: true, out QuickAccessCommand command) && Enum.IsDefined(command))
                commands.Add(command);
        return commands.Order().ToList();
    }

    /// <summary>
    /// Formats a list for storage.
    /// </summary>
    public static string Format(IEnumerable<QuickAccessCommand> commands) =>
        string.Join(',', commands.Distinct().Order());

    /// <summary>
    /// Returns the stored list with <paramref name="command"/> added or removed.
    /// </summary>
    public static string Toggle(string? stored, QuickAccessCommand command, bool show)
    {
        List<QuickAccessCommand> commands = Parse(stored).ToList();
        commands.Remove(command);
        if (show)
            commands.Add(command);
        return Format(commands);
    }
}
