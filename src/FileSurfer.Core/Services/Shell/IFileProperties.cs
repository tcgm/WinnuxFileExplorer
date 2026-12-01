using FileSurfer.Core.Models;
using FileSurfer.Core.ViewModels;

namespace FileSurfer.Core.Services.Shell;

/// <summary>
/// Provides operations for showing platform-specific file property and "Open With" dialogs.
/// </summary>
public interface IFileProperties
{
    /// <summary>
    /// Shows the file properties dialog for the specified entry.
    /// </summary>
    /// <param name="entry">
    /// The file-system entry whose properties should be displayed.
    /// </param>
    /// <returns>
    /// The operation result, including any error details if the dialog could not be shown.
    /// </returns>
    public IResult ShowFileProperties(FileSystemEntryViewModel entry);

    /// <summary>
    /// Shows the properties dialog; changes made in it that can be undone (a rename from the
    /// name box) are passed to <paramref name="recordUndo"/> for the window's undo history.
    /// </summary>
    public IResult ShowFileProperties(
        FileSystemEntryViewModel entry,
        System.Action<Services.FileOperations.Undoable.IUndoableFileOperation> recordUndo
    ) => ShowFileProperties(entry);

    /// <summary>
    /// Shows the properties dialog opened on a specific page: <c>"Security"</c> (Explorer's
    /// Advanced security; the Permissions tab on Linux) or <c>"Sharing"</c>. Falls back to the
    /// general page where the platform has no such page.
    /// </summary>
    public IResult ShowFileProperties(FileSystemEntryViewModel entry, string page) => ShowFileProperties(entry);

    /// <summary>
    /// Gets whether <see cref="ShowFileProperties(FileSystemEntryViewModel, string)"/> has the
    /// given page.
    /// </summary>
    public bool HasPropertiesPage(string page) => false;

    /// <summary>
    /// Shows the Properties sheet of several items (combined size, "N files, M folders").
    /// Platforms without one show the first item's.
    /// </summary>
    public IResult ShowMultipleProperties(System.Collections.Generic.IReadOnlyList<FileSystemEntryViewModel> entries) =>
        ShowFileProperties(entries[0]);

    /// <summary>
    /// Determines whether the specified entry supports an "Open With" action.
    /// </summary>
    /// <param name="entry">
    /// The file-system entry to evaluate.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the platform can present an "Open With" dialog for the entry;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public bool SupportsOpenAs(IFileSystemEntry entry);

    /// <summary>
    /// Shows the "Open With" dialog for the specified entry.
    /// </summary>
    /// <param name="entry">
    /// The file-system entry to open through a selected application.
    /// </param>
    /// <returns>
    /// The operation result, including any error details if the dialog could not be shown.
    /// </returns>
    public IResult ShowOpenAsDialog(IFileSystemEntry entry);

    /// <summary>
    /// Lists the apps registered for the file's type, the default first (Explorer's "Open with"
    /// submenu). Empty where the platform's own dialog is used instead.
    /// </summary>
    public System.Collections.Generic.IReadOnlyList<Views.Dialogs.OpenWithChoice> GetOpenWithApps(IFileSystemEntry entry) => [];

    /// <summary>
    /// Opens the file with one of <see cref="GetOpenWithApps"/>.
    /// </summary>
    public IResult OpenWithApp(IFileSystemEntry entry, Views.Dialogs.OpenWithChoice app) =>
        SimpleResult.Error("Opening with a chosen app isn't supported here.");
}
