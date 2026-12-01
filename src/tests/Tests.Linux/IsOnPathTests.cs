using FileSurfer.Linux;

namespace Tests.Linux;

public sealed class IsOnPathTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("winnux-path-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private string MakeFile(string name, bool executable)
    {
        string file = Path.Combine(_dir, name);
        File.WriteAllText(file, "#!/bin/sh\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(file, executable ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute : UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return file;
    }

    [Fact]
    public void Finds_an_executable_in_a_path_directory()
    {
        if (OperatingSystem.IsWindows())
            return; // a Unix PATH (':'-separated) can't hold a drive-letter path
        MakeFile("myterm", executable: true);
        Assert.True(LinuxDefaultSettingsProvider.IsOnPath("myterm", "/nonexistent:" + _dir));
    }

    [Fact]
    public void Ignores_missing_programs_and_non_executables()
    {
        if (OperatingSystem.IsWindows())
            return;
        MakeFile("notes", executable: false);
        Assert.False(LinuxDefaultSettingsProvider.IsOnPath("notes", _dir));
        Assert.False(LinuxDefaultSettingsProvider.IsOnPath("missing", _dir));
        Assert.False(LinuxDefaultSettingsProvider.IsOnPath("anything", ""));
    }

    [Fact]
    public void A_path_with_a_slash_is_checked_directly()
    {
        string file = MakeFile("direct", executable: true);
        Assert.True(LinuxDefaultSettingsProvider.IsOnPath(file, "/nonexistent"));
    }
}
