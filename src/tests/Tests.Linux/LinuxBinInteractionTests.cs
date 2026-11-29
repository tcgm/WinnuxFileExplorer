using FileSurfer.Core.Extensions;
using FileSurfer.Core.Models;
using FileSurfer.Linux.Services.Shell;
using Mocks;
using Mocks.Services;

namespace Tests.Linux;

public sealed class TestShellCommandHandler : MockShellHandler, IShellCommandHandler
{
    public ValueResult<string> TrashListResult { get; init; } = string.Empty.OkResult();
    public ValueResult<string> TrashPutResult { get; init; } = string.Empty.OkResult();
    public ValueResult<string> TrashRestoreResult { get; init; } = string.Empty.OkResult();

    public string? LastProgramName { get; private set; }
    public string[] LastProgramArgs { get; private set; } = [];

    public string? LastShellCommand { get; private set; }
    public string[] LastShellCommandArgs { get; private set; } = [];

    public override ValueResult<string> ExecuteCommand(string programName, params string[] args)
    {
        RecordCall(nameof(ExecuteCommand), programName, args);
        LastProgramName = programName;
        LastProgramArgs = args;
        return programName switch
        {
            "trash-list" => TrashListResult,
            "trash-put" => TrashPutResult,
            _ => ValueResult<string>.Error($"Unexpected command: {programName}"),
        };
    }

    public ValueResult<string> ExecuteShellCommand(string shellCommand, params string[] args)
    {
        LastShellCommand = shellCommand;
        LastShellCommandArgs = args;
        return TrashRestoreResult;
    }
}

public class LinuxBinInteractionTests
{
    public static TheoryData<bool> Kinds => new() { false, true };

    // Trashing is native now: nothing is run through the shell.
    [Theory]
    [MemberData(nameof(Kinds))]
    public void MoveEntryToTrash_DoesNotShellOut(bool isDir)
    {
        if (OperatingSystem.IsWindows())
            return;

        string root = Directory.CreateTempSubdirectory("winnux-bin-").FullName;
        try
        {
            string path = Path.Combine(root, isDir ? "a-dir" : "a.txt");
            if (isDir)
                Directory.CreateDirectory(path);
            else
                File.WriteAllText(path, "x");
            TestShellCommandHandler shell = new();
            LinuxBinInteraction interaction = new(shell, Path.Combine(root, "Trash"), 1000);

            IResult result = isDir ? interaction.MoveDirToTrash(path) : interaction.MoveFileToTrash(path);

            Assert.True(result.IsOk, string.Join("; ", result.Errors));
            Assert.Null(shell.LastProgramName);
            Assert.False(File.Exists(path) || Directory.Exists(path));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Without_a_user_id_nothing_is_trashed()
    {
        LinuxBinInteraction interaction = new(new TestShellCommandHandler(), "/nonexistent-trash", null);

        Assert.False(interaction.MoveFileToTrash("/tmp/whatever").IsOk);
    }
}
