using System;
using System.Collections.Generic;
using FileSurfer.Core.Models;

namespace FileSurfer.Core.Services.Shell;

/// <summary>
/// An entry in the Recycle Bin / Trash.
/// </summary>
/// <param name="ItemPath">Where the trashed content currently lives (inside the trash).</param>
/// <param name="Name">The entry's original name.</param>
/// <param name="OriginalPath">Where it was deleted from; restoring puts it back here.</param>
/// <param name="DeletedAt">When it was deleted (local time).</param>
/// <param name="IsDirectory">Whether it is a directory.</param>
public sealed record TrashedItem(
    string ItemPath,
    string Name,
    string OriginalPath,
    DateTime DeletedAt,
    bool IsDirectory
);

public interface IBinInteraction : IDisposable
{
    public IResult MoveFileToTrash(string filePath);

    public IResult MoveDirToTrash(string dirPath);

    public IResult RestoreFile(string originalFilePath);

    public IResult RestoreDir(string originalDirPath);

    /// <summary>
    /// Gets whether the trash can be listed and managed (<see cref="ListTrash"/> and friends).
    /// </summary>
    public bool SupportsTrashView => false;

    /// <summary>
    /// Lists everything in the trash, across all drives.
    /// </summary>
    public IReadOnlyList<TrashedItem> ListTrash() => [];

    /// <summary>
    /// Moves <paramref name="item"/> back to its original location. Refuses to overwrite.
    /// </summary>
    public IResult RestoreItem(TrashedItem item) =>
        SimpleResult.Error("Restoring from the trash is not supported here.");

    /// <summary>
    /// Deletes <paramref name="item"/> permanently.
    /// </summary>
    public IResult PurgeItem(TrashedItem item) =>
        SimpleResult.Error("Deleting from the trash is not supported here.");
}
