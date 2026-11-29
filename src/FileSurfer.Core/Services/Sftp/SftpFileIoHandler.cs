using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Extensions;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace FileSurfer.Core.Services.Sftp;

/// <summary>
/// Implements file and directory I/O operations for remote SFTP locations using SSH-backed commands
/// and direct SFTP stream uploads.
/// </summary>
public sealed class SftpFileIoHandler : IFileIoHandler
{
    private readonly SshShellHandler _sshShellHandler;
    private readonly SftpClient _client;

    /// <summary>
    /// Initializes an SFTP I/O handler with the clients required for file transfers and shell commands.
    /// </summary>
    /// <param name="client">
    /// Connected SFTP client used for directory creation and stream upload operations.
    /// </param>
    /// <param name="sshShellHandler">
    /// SSH shell handler used for command-based copy, move, rename, and delete operations.
    /// </param>
    public SftpFileIoHandler(SftpClient client, SshShellHandler sshShellHandler)
    {
        _client = client;
        _sshShellHandler = sshShellHandler;
    }

    public IResult NewFileAt(string dirPath, string fileName)
    {
        if (!RemoteUnixPathTools.IsValidEntryName(fileName))
            return SimpleResult.Error($"\"{fileName}\" is not a valid name.");

        try
        {
            string path = RemoteUnixPathTools.Combine(dirPath, fileName);
            using MemoryStream stream = new();
            _client.UploadFile(stream, path);
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    public IResult NewDirAt(string dirPath, string dirName)
    {
        if (!RemoteUnixPathTools.IsValidEntryName(dirName))
            return SimpleResult.Error($"\"{dirName}\" is not a valid name.");

        try
        {
            _client.CreateDirectory(RemoteUnixPathTools.Combine(dirPath, dirName));
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    public IResult RenameFileAt(string filePath, string newName) => Rename(filePath, newName);

    public IResult RenameDirAt(string dirPath, string newName) => Rename(dirPath, newName);

    public IResult MoveFileTo(string filePath, string destinationDir) =>
        MoveTo(filePath, destinationDir);

    public IResult MoveDirTo(string dirPath, string destinationDir) =>
        MoveTo(dirPath, destinationDir);

    public IResult CopyFileTo(string filePath, string destinationDir)
    {
        string fileName = RemoteUnixPathTools.GetFileName(filePath);
        string newPath = RemoteUnixPathTools.Combine(destinationDir, fileName);
        return FileOpCommand("cp", filePath, newPath);
    }

    public IResult CopyDirTo(string dirPath, string destinationDir)
    {
        string dirName = RemoteUnixPathTools.GetFileName(dirPath);
        string newPath = RemoteUnixPathTools.Combine(destinationDir, dirName);
        return FileOpCommand("cp -r", dirPath, newPath);
    }

    public IResult DuplicateFile(string filePath, string copyName)
    {
        string parent = RemoteUnixPathTools.GetParentDir(filePath);
        string newPath = RemoteUnixPathTools.Combine(parent, copyName);
        return FileOpCommand("cp", filePath, newPath);
    }

    public IResult DuplicateDir(string dirPath, string copyName)
    {
        string parent = RemoteUnixPathTools.GetParentDir(dirPath);
        string newPath = RemoteUnixPathTools.Combine(parent, copyName);
        return FileOpCommand("cp -r", dirPath, newPath);
    }

    public IResult DeleteFile(string filePath)
    {
        string quotedPath = SshShellHandler.Quote(filePath);
        return _sshShellHandler.ExecuteSshCommand($"rm -f -- {quotedPath}");
    }

    public IResult DeleteDir(string dirPath)
    {
        string quotedPath = SshShellHandler.Quote(dirPath);
        return _sshShellHandler.ExecuteSshCommand($"rm -rf -- {quotedPath}");
    }

    public async Task<IResult> WriteFileStreamAsync(
        FileTransferStream fileStream,
        string dirPath,
        ProgressReporter reporter,
        CancellationToken ct,
        bool overwrite = false
    )
    {
        string filePath = RemoteUnixPathTools.Combine(dirPath, fileStream.Name);
        IResult result;
        bool created = false;
        try
        {
            // Unless overwriting was requested, never truncate an existing file: only a file
            // this call created (or was told to replace) may be cleaned up after a failed transfer.
            await using SftpFileStream writeStream = _client.Open(filePath, overwrite ? FileMode.Create : FileMode.CreateNew);
            created = true;
            result = await fileStream.WriteToStreamAsync(writeStream, reporter, ct);
        }
        catch (Exception ex)
        {
            result = SimpleResult.Error(ex.Message);
        }
        if (!result.IsOk && created)
            _ = DeleteFile(filePath);

        return result;
    }

    public Task<IResult> WriteDirStreamAsync(
        DirTransferStream dirStream,
        string dirPath,
        ProgressReporter reporter,
        CancellationToken ct
    ) =>
        dirStream.WriteWithIoHandlerAsync(
            this,
            RemoteUnixPathTools.Instance,
            dirPath,
            reporter,
            ct
        );

    private ValueResult<string> Rename(string path, string newName)
    {
        if (!RemoteUnixPathTools.IsValidEntryName(newName))
            return ValueResult<string>.Error($"\"{newName}\" is not a valid name.");

        string parent = RemoteUnixPathTools.GetParentDir(path);
        string newPath = RemoteUnixPathTools.Combine(parent, newName);
        return FileOpCommand("mv", path, newPath);
    }

    private ValueResult<string> MoveTo(string path, string destDir)
    {
        string name = RemoteUnixPathTools.GetFileName(path);
        string newPath = RemoteUnixPathTools.Combine(destDir, name);
        return FileOpCommand("mv", path, newPath);
    }

    private ValueResult<string> FileOpCommand(string command, string pathA, string pathB)
    {
        string quotedPathA = SshShellHandler.Quote(pathA);
        string quotedPathB = SshShellHandler.Quote(pathB);
        return _sshShellHandler.ExecuteSshCommand($"{command} -- {quotedPathA} {quotedPathB}");
    }
}
