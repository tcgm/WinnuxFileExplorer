using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

/// <summary>
/// The login entry that starts the background copy, in a temporary config folder.
/// </summary>
public sealed class XdgAutostartTests : IDisposable
{
    private readonly string _config = Directory.CreateTempSubdirectory("winnux-xdg-").FullName;

    public void Dispose() => Directory.Delete(_config, true);

    [Fact]
    public void Enable_writes_a_background_entry_and_Disable_removes_it()
    {
        XdgAutostart autostart = new(_config);

        autostart.Enable("/opt/Winnux Explorer/FileSurfer.Linux");

        string entry = File.ReadAllText(Path.Combine(_config, "autostart", XdgAutostart.FileName));
        Assert.Contains("Exec=\"/opt/Winnux Explorer/FileSurfer.Linux\" --background\n", entry);
        Assert.Contains("NoDisplay=true", entry);

        autostart.Disable();
        Assert.False(File.Exists(autostart.EntryPath));
        autostart.Disable(); // nothing to remove: no error
    }

    [Fact]
    public void A_moved_app_updates_the_entry()
    {
        XdgAutostart autostart = new(_config);
        autostart.Enable("/old/FileSurfer.Linux");

        autostart.Enable("/new/FileSurfer.Linux");

        Assert.Contains("Exec=\"/new/FileSurfer.Linux\" --background", File.ReadAllText(autostart.EntryPath));
    }

    [Theory]
    [InlineData("Hidden=true")]
    [InlineData("X-GNOME-Autostart-enabled=false")]
    public void An_entry_the_user_turned_off_stays_off(string off)
    {
        XdgAutostart autostart = new(_config);
        autostart.Enable("/opt/winnux/FileSurfer.Linux");
        File.AppendAllText(autostart.EntryPath, off + "\n");
        string turnedOff = File.ReadAllText(autostart.EntryPath);

        autostart.Enable("/elsewhere/FileSurfer.Linux");

        Assert.Equal(turnedOff, File.ReadAllText(autostart.EntryPath));
    }
}
