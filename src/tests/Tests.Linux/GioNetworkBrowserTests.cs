using FileSurfer.Core.Services.Shell;
using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

public sealed class GioNetworkBrowserTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("winnux-netbrowse-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void List_output_gives_names_and_targets()
    {
        const string output =
            "Windows Network standard::target-uri=smb:///\n"
            + "My NAS standard::target-uri=smb://nas.local/\n"
            + "plain-entry\n";
        Assert.Equal(
            [("Windows Network", "smb:///"), ("My NAS", "smb://nas.local/"), ("plain-entry", null)],
            GioNetworkBrowser.ParseList(output)
        );
    }

    [Fact]
    public void Smb_hosts_are_computers_and_other_services_open_directly()
    {
        IReadOnlyList<NetworkPlace> computers = GioNetworkBrowser.Computers(
            [
                ("Windows Network", "smb:///"),
                ("My NAS", "smb://nas.local/"),
                ("Backup box", "sftp://backup.local/"),
                ("My NAS (again)", "smb://nas.local"),
            ]
        );
        Assert.Equal([new NetworkPlace("My NAS", "smb://nas.local"), new NetworkPlace("Backup box", "sftp://backup.local")], computers);
    }

    [Fact]
    public void Shares_open_as_smb_addresses_without_hidden_admin_shares()
    {
        IReadOnlyList<NetworkPlace> shares = GioNetworkBrowser.Shares("nas", [("media", null), ("my docs", null), ("C$", null), ("IPC$", null)]);
        Assert.Equal([new NetworkPlace("media", "smb://nas/media"), new NetworkPlace("my docs", "smb://nas/my%20docs")], shares);
    }

    [Theory]
    [InlineData("smb://nas", true)]
    [InlineData("smb://nas/", true)]
    [InlineData("smb://nas/media", false)]
    [InlineData("/home/me", false)]
    [InlineData("Network", false)]
    public void Computer_paths_are_smb_hosts_without_a_share(string path, bool computer) =>
        Assert.Equal(computer, new GioNetworkBrowser().IsComputerPath(path));

    [Fact]
    public async Task A_stand_in_gio_is_listed_and_mounted_when_needed()
    {
        if (OperatingSystem.IsWindows())
            return;
        // A fake gio: network:/// lists one NAS; its share list needs a mount first.
        string state = Path.Combine(_dir, "mounted");
        string gio = Path.Combine(_dir, "gio");
        File.WriteAllText(gio, $$"""
            #!/bin/sh
            case "$1" in
              mount) touch "{{state}}"; exit 0 ;;
              list)
                for last; do :; done
                case "$last" in
                  network:///) echo "My NAS standard::target-uri=smb://nas/"; exit 0 ;;
                  smb://nas/)
                    if [ -f "{{state}}" ]; then echo "media"; echo "C\$"; exit 0; fi
                    echo "gio: smb://nas/: The specified location is not mounted" >&2; exit 2 ;;
                esac ;;
            esac
            exit 1
            """.Replace("\r\n", "\n"));
        File.SetUnixFileMode(gio, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        GioNetworkBrowser browser = new(gio);

        Assert.Equal([new NetworkPlace("My NAS", "smb://nas")], await browser.GetComputersAsync(CancellationToken.None));
        var shares = await browser.GetSharesAsync("smb://nas", CancellationToken.None);
        Assert.True(shares.IsOk, string.Join("; ", shares.Errors));
        Assert.Equal([new NetworkPlace("media", "smb://nas/media")], shares.Value);
    }
}
