using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// Moves files and directories to the system trash with <c>trash-put</c> (trash-cli) and restores
/// them natively by reading the freedesktop.org trash directories (see <see cref="FreedesktopTrash"/>).
/// </summary>
public class LinuxBinInteraction : IBinInteraction
{
    private readonly IShellCommandHandler _shellHandler;
    private readonly string _homeTrashDir;
    private readonly int? _uid;

    /// <summary>
    /// Creates a bin interaction for the current user's trash.
    /// </summary>
    public LinuxBinInteraction(IShellCommandHandler shellHandler)
        : this(shellHandler, FreedesktopTrash.HomeTrashDir(), FreedesktopTrash.CurrentUid()) { }

    /// <summary>
    /// Creates a bin interaction for an explicit home trash directory and user id (for tests).
    /// </summary>
    public LinuxBinInteraction(IShellCommandHandler shellHandler, string homeTrashDir, int? uid)
    {
        _shellHandler = shellHandler;
        _homeTrashDir = homeTrashDir;
        _uid = uid;
    }

    public IResult RestoreFile(string originalFilePath) => RestoreEntry(originalFilePath);

    public IResult RestoreDir(string originalDirPath) => RestoreEntry(originalDirPath);

    // Restores the most recently trashed entry from this location. trash-restore picked entries
    // by their index in its own listing, which could restore the wrong item.
    private IResult RestoreEntry(string originalPath)
    {
        FreedesktopTrash.TrashItem? item = FreedesktopTrash.FindNewest(
            originalPath,
            FreedesktopTrash.CandidateDirs(originalPath, _homeTrashDir, _uid)
        );
        return item is null
            ? SimpleResult.Error($"Could not find \"{originalPath}\" in trash.")
            : FreedesktopTrash.Restore(item);
    }

    public IResult MoveFileToTrash(string filePath) => MoveEntryToTrash(filePath);

    public IResult MoveDirToTrash(string dirPath) => MoveEntryToTrash(dirPath);

    private ValueResult<string> MoveEntryToTrash(string path) =>
        _shellHandler.ExecuteCommand("trash-put", path);

    public void Dispose() { }
}
