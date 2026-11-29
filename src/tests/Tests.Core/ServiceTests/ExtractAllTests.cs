using System.IO.Compression;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations;
using Mocks.Services;

namespace Tests.Core.ServiceTests;

/// <summary>
/// Extract all into a chosen folder: it may already exist, but nothing in it is ever replaced or
/// removed.
/// </summary>
public class ExtractAllTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winnux-extract-" + Guid.NewGuid().ToString("N"));
    private readonly MockFileIoHandler _io = new();
    private readonly LocalArchiveManager _manager;

    public ExtractAllTests()
    {
        Directory.CreateDirectory(_root);
        _manager = new LocalArchiveManager(null!, _io);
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

    private string MakeZip(string name, params (string Entry, string Text)[] entries)
    {
        string path = P(name);
        using ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach ((string entry, string text) in entries)
        {
            using StreamWriter writer = new(zip.CreateEntry(entry).Open());
            writer.Write(text);
        }
        return path;
    }

    [Theory]
    [InlineData("photos.zip", "photos")]
    [InlineData("backup.tar.gz", "backup")]
    [InlineData("my.files.7z", "my.files")]
    public void Suggested_folder_drops_the_archive_extension(string archive, string folder) =>
        Assert.Equal(folder, _manager.ExtractFolderName(P(archive)));

    [Fact]
    public async Task Extracts_into_a_new_folder()
    {
        string zip = MakeZip("a.zip", ("one.txt", "1"), ("sub/two.txt", "2"));

        IResult result = await _manager.ExtractArchiveToAsync(zip, P("out"), new ProgressReporter(), CancellationToken.None);

        Assert.True(result.IsOk);
        Assert.Equal("1", File.ReadAllText(P("out", "one.txt")));
        Assert.Equal("2", File.ReadAllText(P("out", "sub", "two.txt")));
    }

    [Fact]
    public async Task Merging_into_an_existing_folder_never_replaces_files()
    {
        string zip = MakeZip("a.zip", ("keep.txt", "from archive"), ("new.txt", "new"));
        Directory.CreateDirectory(P("out"));
        File.WriteAllText(P("out", "keep.txt"), "mine");

        IResult result = await _manager.ExtractArchiveToAsync(zip, P("out"), new ProgressReporter(), CancellationToken.None);

        Assert.False(result.IsOk);
        Assert.Contains("1 item was not extracted", result.Errors.First());
        Assert.Equal("mine", File.ReadAllText(P("out", "keep.txt")));
        Assert.Equal("new", File.ReadAllText(P("out", "new.txt")));
    }

    [Fact]
    public async Task A_failure_never_removes_a_folder_that_was_already_there()
    {
        string bad = P("bad.zip");
        File.WriteAllText(bad, "this is not a zip file");
        Directory.CreateDirectory(P("out"));
        File.WriteAllText(P("out", "mine.txt"), "mine");

        IResult result = await _manager.ExtractArchiveToAsync(bad, P("out"), new ProgressReporter(), CancellationToken.None);

        Assert.False(result.IsOk);
        Assert.DoesNotContain(_io.Calls, c => c.Method == nameof(MockFileIoHandler.DeleteDir));
        Assert.True(File.Exists(P("out", "mine.txt")));
    }

    [Fact]
    public async Task A_failure_removes_the_folder_it_created()
    {
        string bad = P("bad.zip");
        File.WriteAllText(bad, "this is not a zip file");

        IResult result = await _manager.ExtractArchiveToAsync(bad, P("out"), new ProgressReporter(), CancellationToken.None);

        Assert.False(result.IsOk);
        Assert.Contains(_io.Calls, c => c.Method == nameof(MockFileIoHandler.DeleteDir));
    }

    [Fact]
    public async Task Refuses_a_destination_that_is_a_file()
    {
        string zip = MakeZip("a.zip", ("one.txt", "1"));
        File.WriteAllText(P("out"), "a file");

        IResult result = await _manager.ExtractArchiveToAsync(zip, P("out"), new ProgressReporter(), CancellationToken.None);

        Assert.False(result.IsOk);
        Assert.Equal("a file", File.ReadAllText(P("out")));
    }
}
