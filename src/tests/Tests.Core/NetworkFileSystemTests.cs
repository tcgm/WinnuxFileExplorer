using System.Diagnostics.CodeAnalysis;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Services.Shell;
using Mocks.Models;
using Mocks.Services;

namespace Tests.Core;

public class NetworkFileSystemTests
{
    private sealed class FakeBrowser : INetworkBrowser
    {
        public Task<IReadOnlyList<NetworkPlace>> GetComputersAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<NetworkPlace>>([new("nas", "smb://nas"), new("backup", "smb://backup")]);

        public bool IsComputerPath(string path) => path is "smb://nas" or "smb://backup";

        public Task<ValueResult<IReadOnlyList<NetworkPlace>>> GetSharesAsync(string computerPath, CancellationToken ct) =>
            Task.FromResult(computerPath == "smb://nas"
                ? ValueResult<IReadOnlyList<NetworkPlace>>.Ok([new NetworkPlace("media", "smb://nas/media")])
                : ValueResult<IReadOnlyList<NetworkPlace>>.Error("Access denied"));
    }

    private sealed class PlainLocal : LocalFileInfoProvider
    {
        public override bool IsLinkedToDirectory(string linkPath, [NotNullWhen(true)] out string? directory)
        {
            directory = null;
            return false;
        }
        public override bool IsHidden(string path, bool isDirectory) => false;
        public override string GetRoot() => "/";
        public override DriveEntryInfo[] GetDrives() => [];
        public override IEnumerable<string> GetSpecialFolders() => [];
    }

    private static NetworkFileSystem Network() =>
        new(
            new LocalFileSystem
            {
                LocalFileInfoProvider = new PlainLocal(),
                LocalShellHandler = new MockShellHandler(),
                IconProvider = new MockIconProvider(),
                ArchiveManager = new MockArchiveManager(),
                FileIoHandler = new MockFileIoHandler(),
                BinInteraction = new MockBinInteraction(),
                FileProperties = new MockFileProperties(),
                GitIntegration = new MockGitIntegration(),
            },
            new FakeBrowser()
        );

    [Fact]
    public async Task The_root_lists_computers_sorted_as_folders()
    {
        var root = await Network().FileInfoProvider.GetPathEntriesAsync(NetworkFileSystem.RootPath, true, true, CancellationToken.None);
        Assert.True(root.IsOk);
        Assert.Equal(["backup", "nas"], root.Value.Dirs.Select(d => d.Name));
        Assert.Equal("smb://nas", root.Value.Dirs[1].PathToEntry);
        Assert.Empty(root.Value.Files);
    }

    [Fact]
    public async Task A_computer_lists_its_shares_and_errors_come_through()
    {
        NetworkFileSystem network = Network();
        var nas = await network.FileInfoProvider.GetPathEntriesAsync("smb://nas", true, true, CancellationToken.None);
        Assert.Equal([("media", "smb://nas/media")], nas.Value.Dirs.Select(d => (d.Name, d.PathToEntry)));

        var denied = await network.FileInfoProvider.GetPathEntriesAsync("smb://backup", true, true, CancellationToken.None);
        Assert.False(denied.IsOk);
        Assert.Contains("Access denied", denied.Errors);
    }

    [Fact]
    public void Only_the_root_and_computers_are_shown_and_nothing_can_be_written()
    {
        NetworkFileSystem network = Network();
        Assert.True(network.Shows("Network"));
        Assert.True(network.Shows("smb://nas"));
        Assert.False(network.Shows("smb://nas/media"));
        Assert.False(network.FileIoHandler.NewDirAt("Network", "x").IsOk);
    }
}
