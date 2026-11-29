using FileSurfer.Core.Models;

namespace Tests.Core.PathToolsTests;

/// <summary>
/// A rename or new-entry name that contains a separator or is "." / ".." would place the entry
/// in a different directory, so it must be rejected.
/// </summary>
public class EntryNameValidationTests
{
    [Theory]
    [InlineData("notes.txt")]
    [InlineData("New Folder")]
    [InlineData(".hidden")]
    [InlineData("...")]
    [InlineData("name (2)")]
    public void Local_AcceptsOrdinaryNames(string name) =>
        Assert.True(LocalPathTools.IsValidEntryName(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../x")]
    [InlineData("sub/x")]
    [InlineData("a\0b")]
    public void Local_RejectsNamesThatEscapeOrAreEmpty(string? name) =>
        Assert.False(LocalPathTools.IsValidEntryName(name));

    [Fact]
    public void Local_RejectsPlatformSeparators()
    {
        Assert.False(LocalPathTools.IsValidEntryName($"a{LocalPathTools.DirSeparator}b"));
        Assert.False(LocalPathTools.IsValidEntryName($"a{LocalPathTools.OtherSeparator}b"));
        if (OperatingSystem.IsWindows())
            Assert.False(LocalPathTools.IsValidEntryName(@"..\x"));
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData(@"back\slash")] // legal in a Unix file name
    public void RemoteUnix_AcceptsOrdinaryNames(string name) =>
        Assert.True(RemoteUnixPathTools.IsValidEntryName(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../x")]
    [InlineData("sub/x")]
    [InlineData("a\0b")]
    public void RemoteUnix_RejectsNamesThatEscapeOrAreEmpty(string? name) =>
        Assert.False(RemoteUnixPathTools.IsValidEntryName(name));
}
