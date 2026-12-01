using FileSurfer.Windows.Services.Shell;

namespace Tests.Windows;

public class WNetNetworkBrowserTests
{
    [Theory]
    [InlineData(@"\\nas", "nas")]
    [InlineData(@"\\nas\", "nas")]
    [InlineData(@"\\nas\media", null)]
    [InlineData(@"\\?\C:\x", null)]
    [InlineData(@"C:\Users", null)]
    [InlineData("Network", null)]
    public void Computer_paths_are_hosts_without_a_share(string path, string? host) =>
        Assert.Equal(host, WNetNetworkBrowser.HostOf(path));

    [Fact]
    public async Task This_computers_shares_can_be_listed()
    {
        // The local machine always answers; whatever it shares, hidden ones (C$, ADMIN$) are left out.
        var shares = await new WNetNetworkBrowser().GetSharesAsync(@"\\localhost", CancellationToken.None);
        Assert.True(shares.IsOk, string.Join("; ", shares.Errors));
        Assert.DoesNotContain(shares.Value, s => s.Name.EndsWith('$'));
        Assert.All(shares.Value, s => Assert.StartsWith(@"\\localhost\", s.Path));
    }

    [Fact]
    public async Task Listing_computers_does_not_fail() =>
        Assert.NotNull(await new WNetNetworkBrowser().GetComputersAsync(CancellationToken.None));
}
