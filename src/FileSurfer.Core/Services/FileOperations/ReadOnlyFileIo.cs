using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;

namespace FileSurfer.Core.Services.FileOperations;

/// <summary>
/// File operations for a view that can't be changed (a compressed folder, the Network folder):
/// everything is refused with <c>message</c>.
/// </summary>
public sealed class ReadOnlyFileIo(string message) : IFileIoHandler
{
    private IResult Refused() => SimpleResult.Error(message);

    public IResult NewFileAt(string dirPath, string fileName) => Refused();
    public IResult NewDirAt(string dirPath, string dirName) => Refused();
    public IResult RenameFileAt(string filePath, string newName) => Refused();
    public IResult RenameDirAt(string dirPath, string newName) => Refused();
    public IResult MoveFileTo(string filePath, string destinationDir) => Refused();
    public IResult MoveDirTo(string dirPath, string destinationDir) => Refused();
    public IResult CopyFileTo(string filePath, string destinationDir) => Refused();
    public IResult CopyDirTo(string dirPath, string destinationDir) => Refused();
    public IResult DuplicateFile(string filePath, string copyName) => Refused();
    public IResult DuplicateDir(string dirPath, string copyName) => Refused();
    public IResult DeleteFile(string filePath) => Refused();
    public IResult DeleteDir(string dirPath) => Refused();

    public Task<IResult> WriteFileStreamAsync(FileTransferStream fileStream, string dirPath, ProgressReporter reporter, CancellationToken ct, bool overwrite = false) =>
        Task.FromResult(Refused());

    public Task<IResult> WriteDirStreamAsync(DirTransferStream dirStream, string dirPath, ProgressReporter reporter, CancellationToken ct) =>
        Task.FromResult(Refused());
}
