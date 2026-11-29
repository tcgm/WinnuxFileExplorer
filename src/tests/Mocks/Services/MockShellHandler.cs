using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace Mocks.Services;

public class MockShellHandler : ServiceMock, ILocalShellHandler
{
    public virtual IResult CreateFileLink(string filePath)
    {
        RecordCall(nameof(CreateFileLink), filePath);
        return SimpleResult.Ok();
    }

    public virtual IResult CreateLinkIn(string targetPath, string destinationDir)
    {
        RecordCall(nameof(CreateLinkIn), targetPath, destinationDir);
        return SimpleResult.Ok();
    }

    public virtual IResult CreateDirectoryLink(string dirPath)
    {
        RecordCall(nameof(CreateDirectoryLink), dirPath);
        return SimpleResult.Ok();
    }

    public virtual ValueResult<string> ExecuteCommand(string programName, params string[] args)
    {
        RecordCall(nameof(ExecuteCommand), programName, args);
        return ValueResult<string>.Ok(string.Empty);
    }

    public virtual Task<ValueResult<string>> ExecuteCommandAsync(
        string programName,
        params string[] args
    )
    {
        RecordCall(nameof(ExecuteCommandAsync), programName, args);
        return Task.FromResult(ValueResult<string>.Ok(string.Empty));
    }

    public IResult OpenTerminalAt(string dirPath)
    {
        RecordCall(nameof(OpenTerminalAt), dirPath);
        return SimpleResult.Ok();
    }

    public IResult OpenElevatedTerminalAt(string dirPath)
    {
        RecordCall(nameof(OpenElevatedTerminalAt), dirPath);
        return SimpleResult.Ok();
    }

    public bool IsRunnableProgram(string filePath)
    {
        RecordCall(nameof(IsRunnableProgram), filePath);
        return false;
    }

    public IResult RunProgram(string filePath)
    {
        RecordCall(nameof(RunProgram), filePath);
        return SimpleResult.Ok();
    }

    public IResult OpenFile(string filePath)
    {
        RecordCall(nameof(OpenFile), filePath);
        return SimpleResult.Ok();
    }

    public IResult OpenInNotepad(string filePath)
    {
        RecordCall(nameof(OpenInNotepad), filePath);
        return SimpleResult.Ok();
    }
}
