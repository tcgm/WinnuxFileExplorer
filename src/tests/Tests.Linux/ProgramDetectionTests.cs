using System.Text;
using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

/// <summary>
/// Opening a file must only offer to run it when it really is a program, not merely because it
/// has an execute bit (as every file on an NTFS/exFAT mount does).
/// </summary>
public class ProgramDetectionTests
{
    [Fact]
    public void ElfHeader_IsProgram() =>
        Assert.True(LinuxShellHandler.IsProgramHeader([0x7F, (byte)'E', (byte)'L', (byte)'F']));

    [Fact]
    public void Shebang_IsProgram() =>
        Assert.True(LinuxShellHandler.IsProgramHeader(Encoding.ASCII.GetBytes("#!/b")));

    [Theory]
    [InlineData("hell")] // plain text
    [InlineData("%PDF")]
    [InlineData("#")] // shorter than a shebang
    [InlineData("")]
    public void OtherContent_IsNotProgram(string header) =>
        Assert.False(LinuxShellHandler.IsProgramHeader(Encoding.ASCII.GetBytes(header)));

    [Fact]
    public void PngHeader_IsNotProgram() =>
        Assert.False(LinuxShellHandler.IsProgramHeader([0x89, (byte)'P', (byte)'N', (byte)'G']));

    [Fact]
    public void MissingFile_IsNotProgram() =>
        Assert.False(new LinuxShellHandler().IsRunnableProgram(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())));

    // Explorer runs an .exe or .bat when opened; shell scripts and programs do the same here.
    [Fact]
    public void Scripts_and_programs_run_on_open_other_executables_ask()
    {
        string dir = Directory.CreateTempSubdirectory("winnux-run-").FullName;
        try
        {
            string Write(string name, byte[] content, bool executable)
            {
                string path = Path.Combine(dir, name);
                File.WriteAllBytes(path, content);
                if (executable && !OperatingSystem.IsWindows())
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                return path;
            }
            LinuxShellHandler shell = new();

            // Like .bat and .ps1 on Windows: no execute bit needed.
            Assert.True(shell.RunsOnOpen(Write("build.sh", Encoding.ASCII.GetBytes("echo hi\n"), executable: false)));
            Assert.True(shell.RunsOnOpen(Write("setup.run", Encoding.ASCII.GetBytes("#!/bin/sh\n"), executable: false)));
            Assert.True(shell.RunsOnOpen(Write("script", Encoding.ASCII.GetBytes("#!/usr/bin/env python3\n"), executable: false)));
            Assert.True(shell.RunsOnOpen(Write("tool", [0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1], executable: false)));
            Assert.False(shell.RunsOnOpen(Write("notes.txt", Encoding.ASCII.GetBytes("hello"), executable: true)));
            if (!OperatingSystem.IsWindows())
            {
                // A program gets its owner's execute bit when it's run.
                string tool = Write("tool2", [0x7F, (byte)'E', (byte)'L', (byte)'F'], executable: false);
                File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                Assert.Null(LinuxShellHandler.MakeExecutable(tool));
                Assert.True(File.GetUnixFileMode(tool).HasFlag(UnixFileMode.UserExecute));
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Scripts_run_with_their_interpreter()
    {
        Assert.Equal(["/usr/bin/env", "bash", "/s/a.sh"], LinuxShellHandler.ScriptCommand("/s/a.sh", "#!/usr/bin/env bash", _ => true));
        Assert.Equal(["/bin/zsh", "/s/a.sh"], LinuxShellHandler.ScriptCommand("/s/a.sh", "#! /bin/zsh", _ => true));
        Assert.Equal(["bash", "/s/a.sh"], LinuxShellHandler.ScriptCommand("/s/a.sh", "echo hi", _ => true));
        Assert.Equal(["/bin/sh", "/s/a.sh"], LinuxShellHandler.ScriptCommand("/s/a.sh", null, _ => false));
        Assert.Equal(["/bin/sh", "/s/x.run"], LinuxShellHandler.ScriptCommand("/s/x.run", "", _ => true));
    }
}
