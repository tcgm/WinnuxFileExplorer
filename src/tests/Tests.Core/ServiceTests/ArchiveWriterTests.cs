using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations;
using Mocks.Services;

namespace Tests.Core.ServiceTests;

/// <summary>
/// Every format "Compress to" offers must round-trip through our own extractor.
/// </summary>
public class ArchiveWriterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winnux-archive-" + Guid.NewGuid().ToString("N"));

    public ArchiveWriterTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src", "folder", "sub"));
        Directory.CreateDirectory(Path.Combine(_root, "src", "folder", "empty"));
        File.WriteAllText(Path.Combine(_root, "src", "single.txt"), "single");
        File.WriteAllText(Path.Combine(_root, "src", "folder", "a.txt"), "a");
        File.WriteAllBytes(Path.Combine(_root, "src", "folder", "sub", "b.bin"), Enumerable.Range(0, 300_000).Select(i => (byte)(i % 251)).ToArray());
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException) { }
    }

    private string P(params string[] parts) => Path.Combine([_root, .. parts]);

    public static TheoryData<ArchiveFormat> Formats() => new(ArchiveFormats.All);

    [Theory]
    [MemberData(nameof(Formats))]
    public async Task Round_trips(ArchiveFormat format)
    {
        string archive = P("out" + ArchiveFormats.Extension(format));
        ProgressReporter reporter = new();

        ArchiveWriter.Create([P("src", "single.txt"), P("src", "folder")], archive, format, reporter, CancellationToken.None);

        Assert.Equal(reporter.TotalBytes, reporter.DoneBytes);
        LocalArchiveManager reader = new(null!, new MockFileIoHandler());
        Assert.True(reader.IsArchived(archive));
        IResult result = await reader.ExtractArchiveToAsync(archive, P("x"), new ProgressReporter(), CancellationToken.None);

        Assert.True(result.IsOk, string.Join("; ", result.Errors));
        Assert.Equal("single", File.ReadAllText(P("x", "single.txt")));
        Assert.Equal("a", File.ReadAllText(P("x", "folder", "a.txt")));
        Assert.Equal(File.ReadAllBytes(P("src", "folder", "sub", "b.bin")), File.ReadAllBytes(P("x", "folder", "sub", "b.bin")));
    }

    [Theory]
    [InlineData(ArchiveFormat.Zip)]
    [InlineData(ArchiveFormat.Tar)]
    public async Task Keeps_empty_folders(ArchiveFormat format)
    {
        string archive = P("out" + ArchiveFormats.Extension(format));
        ArchiveWriter.Create([P("src", "folder")], archive, format, new ProgressReporter(), CancellationToken.None);

        await new LocalArchiveManager(null!, new MockFileIoHandler()).ExtractArchiveToAsync(archive, P("x"), new ProgressReporter(), CancellationToken.None);

        Assert.True(Directory.Exists(P("x", "folder", "empty")));
    }

    [Fact]
    public void Never_overwrites_an_existing_file()
    {
        File.WriteAllText(P("taken.zip"), "mine");

        Assert.Throws<IOException>(() =>
            ArchiveWriter.Create([P("src", "single.txt")], P("taken.zip"), ArchiveFormat.Zip, new ProgressReporter(), CancellationToken.None)
        );
        Assert.Equal("mine", File.ReadAllText(P("taken.zip")));
    }

    [Fact]
    public void Cancelling_removes_the_partial_archive()
    {
        using CancellationTokenSource cts = new();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            ArchiveWriter.Create([P("src", "folder")], P("c.zip"), ArchiveFormat.Zip, new ProgressReporter(), cts.Token)
        );
        Assert.False(File.Exists(P("c.zip")));
    }
}
