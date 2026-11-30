using System.Collections.Generic;
using FileSurfer.Core.Models;

namespace FileSurfer.Core.Services.Dialogs;

/// <summary>
/// Builds the confirmation prompt shown before entries are permanently deleted, worded like
/// Windows 10 File Explorer's "Delete File" / "Delete Folder" / "Delete Multiple Items" dialogs.
/// </summary>
public static class DeleteConfirmation
{
    /// <summary>
    /// Returns the dialog title and question for permanently deleting <paramref name="entries"/>.
    /// </summary>
    /// <param name="entries">
    /// Entries about to be permanently deleted. Must not be empty.
    /// </param>
    public static (string Title, string Question) ForPermanentDelete(
        IReadOnlyList<IFileSystemEntry> entries
    )
    {
        if (entries.Count == 1)
        {
            IFileSystemEntry entry = entries[0];
            string kind = entry is DirectoryEntry ? "folder" : "file";
            string title = entry is DirectoryEntry ? "Delete Folder" : "Delete File";
            return (
                title,
                $"Are you sure you want to permanently delete this {kind}?\n\n{entry.Name}"
            );
        }

        return (
            "Delete Multiple Items",
            $"Are you sure you want to permanently delete these {entries.Count} items?"
        );
    }

    /// <summary>
    /// Explorer's question before moving items to the Recycle Bin (when "Show recycle
    /// confirmation" is on).
    /// </summary>
    public static (string Title, string Question) ForRecycle(IReadOnlyList<IFileSystemEntry> entries)
    {
        if (entries.Count == 1)
        {
            IFileSystemEntry entry = entries[0];
            string kind = entry is DirectoryEntry ? "folder" : "file";
            string title = entry is DirectoryEntry ? "Delete Folder" : "Delete File";
            return (title, $"Are you sure you want to move this {kind} to the Recycle Bin?\n\n{entry.Name}");
        }

        return ("Delete Multiple Items", $"Are you sure you want to move these {entries.Count} items to the Recycle Bin?");
    }
}
