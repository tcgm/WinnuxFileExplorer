using ReactiveUI;

namespace FileSurfer.Core.ViewModels;

/// <summary>
/// A group header row in the file list (Explorer's "Group by"): title, item count, and whether
/// the group is collapsed.
/// </summary>
public sealed class GroupHeaderViewModel : ReactiveObject
{
    public string Title { get; }

    public int Count { get; }

    public bool IsCollapsed { get; }

    /// <summary>
    /// Gets the header text, e.g. "Documents (5)".
    /// </summary>
    public string Label => $"{Title} ({Count})";

    /// <summary>
    /// Gets the chevron: pointing right when collapsed, down when expanded.
    /// </summary>
    public string Chevron => IsCollapsed ? "›" : "⌄";

    public GroupHeaderViewModel(string title, int count, bool isCollapsed)
    {
        Title = title;
        Count = count;
        IsCollapsed = isCollapsed;
    }
}
