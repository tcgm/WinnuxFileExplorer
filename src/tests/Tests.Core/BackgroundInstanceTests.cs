using FileSurfer.Core;

namespace Tests.Core;

/// <summary>
/// The background copy's command-line flags.
/// </summary>
public class BackgroundInstanceTests
{
    [Fact]
    public void Recognises_its_flags()
    {
        Assert.True(BackgroundInstance.IsBackgroundStart(["--background"]));
        Assert.False(BackgroundInstance.IsBackgroundStart(["/home/me/--background-music"]));
        Assert.True(BackgroundInstance.IsQuit(["--quit"]));
        Assert.False(BackgroundInstance.IsQuit([]));
        Assert.False(BackgroundInstance.IsQuit(null));
    }

    [Fact]
    public void Folders_are_what_is_left_without_the_flags()
    {
        Assert.Equal(["/home/me"], BackgroundInstance.WithoutFlags(["--background", "/home/me"]));
        Assert.Empty(BackgroundInstance.WithoutFlags(["--quit"]));
        Assert.Empty(BackgroundInstance.WithoutFlags(null));
    }

    [Fact]
    public void The_files_are_unchanged_while_the_tests_run() =>
        Assert.False(BackgroundInstance.BinaryReplaced());

    [Fact]
    public void New_settings_keep_running_in_the_background() =>
        Assert.True(new SettingsRecord().stayInBackground);
}
