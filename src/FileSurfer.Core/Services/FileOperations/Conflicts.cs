using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Threading;
using FileSurfer.Core.Services.Dialogs;

namespace FileSurfer.Core.Services.FileOperations;

/// <summary>
/// The answer to Explorer's "Replace or Skip Files".
/// </summary>
public enum FileConflictChoice
{
    Replace,
    Skip,
    Cancel,
}

/// <summary>
/// The answer to Explorer's "Confirm Folder Replace" (merge the folders?).
/// </summary>
public enum FolderConflictChoice
{
    Merge,
    Skip,
    Cancel,
}

/// <summary>
/// One side of a conflict, for the dialog's comparison.
/// </summary>
public sealed record ConflictSide(string Path, long? Size, DateTime? Modified)
{
    /// <summary>
    /// Reads a local file's size and modification time (nulls when it can't be read).
    /// </summary>
    public static ConflictSide Of(string path)
    {
        try
        {
            FileInfo info = new(path);
            return info.Exists ? new ConflictSide(path, info.Length, info.LastWriteTime) : new ConflictSide(path, null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new ConflictSide(path, null, null);
        }
    }
}

/// <summary>
/// A file being copied or moved onto a file of the same name.
/// </summary>
public sealed record FileConflict(string Name, ConflictSide Source, ConflictSide Destination, bool Move);

/// <summary>
/// A folder being copied or moved onto a folder of the same name.
/// </summary>
public sealed record FolderConflict(string Name, string SourcePath, string DestinationPath, bool Move);

/// <summary>
/// A dialog answer plus its "Do this for all conflicts" box.
/// </summary>
public sealed record ConflictAnswer<T>(T Choice, bool ForAll);

/// <summary>
/// Decides what happens when a copy or move meets an existing name. Called from the
/// operation's worker thread; it may block while the user answers.
/// </summary>
public interface IConflictResolver
{
    public FileConflictChoice ResolveFile(FileConflict conflict);

    public FolderConflictChoice ResolveFolder(FolderConflict conflict);

    /// <summary>
    /// The replaced file couldn't go to the Recycle Bin: may it be deleted permanently?
    /// </summary>
    public bool ConfirmPermanentReplace(string path);

    /// <summary>
    /// Explorer's "File In Use": <paramref name="path"/> is open in another program. Try again,
    /// skip it, or cancel the operation.
    /// </summary>
    public InUseChoice ResolveInUse(string path, bool move) => InUseChoice.Skip;
}

/// <summary>
/// The answers to Explorer's "File In Use" dialog.
/// </summary>
public enum InUseChoice
{
    TryAgain,
    Skip,
    Cancel,
}

/// <summary>
/// Asks through the dialogs, remembering "Do this for all conflicts" for the rest of one
/// operation. Create one per operation.
/// </summary>
public sealed class DialogConflictResolver(IDialogService dialogs) : IConflictResolver
{
    private FileConflictChoice? _allFiles;
    private FolderConflictChoice? _allFolders;
    private bool? _allPermanent;

    public FileConflictChoice ResolveFile(FileConflict conflict)
    {
        if (_allFiles is { } all)
            return all;
        if (Ask(() => dialogs.FileConflictDialogAsync(conflict)) is not { } answer)
            return FileConflictChoice.Skip;
        if (answer.ForAll && answer.Choice != FileConflictChoice.Cancel)
            _allFiles = answer.Choice;
        return answer.Choice;
    }

    public FolderConflictChoice ResolveFolder(FolderConflict conflict)
    {
        if (_allFolders is { } all)
            return all;
        if (Ask(() => dialogs.FolderConflictDialogAsync(conflict)) is not { } answer)
            return FolderConflictChoice.Skip;
        if (answer.ForAll && answer.Choice != FolderConflictChoice.Cancel)
            _allFolders = answer.Choice;
        return answer.Choice;
    }

    public bool ConfirmPermanentReplace(string path)
    {
        if (_allPermanent is { } all)
            return all;
        bool yes = Ask(() => dialogs.ConfirmationDialogAsync(
            "Replace File",
            $"\"{Path.GetFileName(path)}\" can't be moved to the Recycle Bin.\n\nDo you want to permanently replace it?"
        ));
        _allPermanent = yes;
        return yes;
    }

    public InUseChoice ResolveInUse(string path, bool move) =>
        Ask(() => dialogs.ChoiceDialogAsync(
            "File In Use",
            $"The action can't be completed because \"{Path.GetFileName(path)}\" is open in another program.\n\n"
                + "Close the file and try again.",
            "Try Again",
            "Skip",
            cancelText: "Cancel"
        )) switch
        {
            true => InUseChoice.TryAgain,
            false => InUseChoice.Skip,
            null => InUseChoice.Cancel,
        };

    // The worker waits for the dialog on the UI thread. On the UI thread itself it can't wait,
    // so nothing is asked (the default answer is used).
    private static T? Ask<T>(Func<Task<T>> show)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return default;
        return Dispatcher.UIThread.InvokeAsync(show).GetAwaiter().GetResult();
    }
}
