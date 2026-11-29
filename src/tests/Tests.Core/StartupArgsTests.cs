using FileSurfer.Core;

namespace Tests.Core;

public class StartupArgsTests
{
    private static readonly string Root = Path.GetPathRoot(Path.GetTempPath())!;
    private static readonly string Docs = Path.Combine(Root, "home", "docs");
    private static readonly string Pics = Path.Combine(Root, "home", "pics");
    private static readonly string Report = Path.Combine(Docs, "report.pdf");

    private static string? Resolve(params string[] args) =>
        StartupArgs.ResolveInitialDirectory(
            args,
            p => p == Docs || p == Pics,
            p => p == Report
        );

    [Fact]
    public void NoArgs_ReturnsNull() => Assert.Null(Resolve());

    [Fact]
    public void SingleDirectory_IsUsed() => Assert.Equal(Docs, Resolve(Docs));

    [Fact]
    public void MultipleArgs_UsesFirstExistingInsteadOfExiting() =>
        Assert.Equal(Pics, Resolve(Path.Combine(Root, "missing"), Pics, Docs));

    [Fact]
    public void FilePath_OpensContainingDirectory() => Assert.Equal(Docs, Resolve(Report));

    [Fact]
    public void FileUri_IsDecoded() => Assert.Equal(Docs, Resolve(new Uri(Docs).AbsoluteUri));

    [Fact]
    public void NonFileUri_IsSkipped() => Assert.Null(Resolve("https://example.com/"));

    [Fact]
    public void OnlyMissingPaths_ReturnsNull() => Assert.Null(Resolve(Path.Combine(Root, "nope")));
}
