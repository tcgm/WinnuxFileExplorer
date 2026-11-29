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
}
