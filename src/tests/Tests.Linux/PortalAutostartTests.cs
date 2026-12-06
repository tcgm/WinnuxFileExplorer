using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

/// <summary>
/// The Flatpak's login entry, requested from the Background portal: when a request is needed
/// (the portal itself isn't called here).
/// </summary>
public sealed class PortalAutostartTests : IDisposable
{
    private const string AppId = "io.github.tcgm.WinnuxExplorer";
    private readonly string _config = Directory.CreateTempSubdirectory("winnux-portal-").FullName;

    public void Dispose() => Directory.Delete(_config, true);

    private PortalAutostart Create() => new(AppId, _config);

    private void WriteEntry(string text)
    {
        Directory.CreateDirectory(Path.Combine(_config, "autostart"));
        File.WriteAllText(Path.Combine(_config, "autostart", AppId + ".desktop"), text);
    }

    [Fact]
    public void The_entry_is_the_one_the_portal_writes_for_the_app()
    {
        Assert.Equal(Path.Combine(_config, "autostart", AppId + ".desktop"), Create().EntryPath);
        Assert.Equal(["winnuxexplorer", "--background"], PortalAutostart.CommandLine);
    }

    [Fact]
    public void With_no_entry_only_enabling_asks()
    {
        Assert.True(Create().NeedsRequest(autostart: true));
        Assert.False(Create().NeedsRequest(autostart: false));
    }

    [Fact]
    public void An_existing_background_entry_needs_no_request_to_enable_but_one_to_disable()
    {
        WriteEntry("[Desktop Entry]\nExec=flatpak run --command=winnuxexplorer " + AppId + " --background\n");

        Assert.False(Create().NeedsRequest(autostart: true));
        Assert.True(Create().NeedsRequest(autostart: false));
    }

    [Fact]
    public void An_entry_without_the_background_flag_is_replaced()
    {
        WriteEntry("[Desktop Entry]\nExec=flatpak run " + AppId + "\n");

        Assert.True(Create().NeedsRequest(autostart: true));
    }

    [Fact]
    public void An_entry_the_user_turned_off_stays_off()
    {
        WriteEntry("[Desktop Entry]\nExec=flatpak run " + AppId + "\nX-GNOME-Autostart-enabled=false\n");

        Assert.False(Create().NeedsRequest(autostart: true));
    }

    [Fact]
    public void The_request_path_follows_the_portal_convention()
    {
        Assert.Equal(
            "/org/freedesktop/portal/desktop/request/1_42/winnuxabc",
            PortalAutostart.RequestPath(":1.42", "winnuxabc")
        );
    }
}
