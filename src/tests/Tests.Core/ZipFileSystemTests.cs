using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using Mocks.Models;
using Mocks.Services;

namespace Tests.Core;

public sealed class ZipFileSystemTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("winnux-zipfs-").FullName;
    private readonly string _zip;
    private readonly ZipFileSystem _fs;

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

    public ZipFileSystemTests()
    {
        _zip = Path.Combine(_dir, "photos.zip");
        using (ZipArchive archive = ZipFile.Open(_zip, ZipArchiveMode.Create))
        {
            Write(archive, "readme.txt", "hello");
            Write(archive, "2024/a.jpg", "jpeg");
            archive.CreateEntry("empty/"); // an explicit folder entry
            Write(archive, "deep/inner/b.txt", "deep"); // folders only implied
        }
        LocalFileSystem local = new()
        {
            LocalFileInfoProvider = new PlainLocal(),
            LocalShellHandler = new MockShellHandler(),
            IconProvider = new MockIconProvider(),
            ArchiveManager = new MockArchiveManager(),
            FileIoHandler = new MockFileIoHandler(),
            BinInteraction = new MockBinInteraction(),
            FileProperties = new MockFileProperties(),
            GitIntegration = new MockGitIntegration(),
        };
        _fs = new ZipFileSystem(local);
    }

    private static void Write(ZipArchive archive, string name, string text)
    {
        using StreamWriter writer = new(archive.CreateEntry(name).Open());
        writer.Write(text);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private string In(params string[] parts) => Path.Combine([_zip, .. parts]);

    [Fact]
    public void Paths_split_into_the_archive_and_the_path_inside()
    {
        Assert.Equal((_zip, ""), ZipFileSystem.Split(_zip));
        Assert.Equal((_zip, "2024/a.jpg"), ZipFileSystem.Split(In("2024", "a.jpg")));
        Assert.Null(ZipFileSystem.Split(_dir));
        Assert.Null(ZipFileSystem.Split(Path.Combine(_dir, "notzip.zip"))); // no such file
    }

    [Fact]
    public void The_root_lists_files_and_folders_including_implied_ones()
    {
        DirectoryContents root = _fs.FileInfoProvider.GetPathEntries(_zip, true, true).Value;
        Assert.Equal(["2024", "deep", "empty"], root.Dirs.Select(d => d.Name).Order());
        Assert.Equal(["readme.txt"], root.Files.Select(f => f.Name));
        Assert.Equal(5, root.Files[0].SizeB);
        Assert.Equal(In("2024"), root.Dirs.First(d => d.Name == "2024").PathToEntry);

        DirectoryContents deep = _fs.FileInfoProvider.GetPathEntries(In("deep"), true, true).Value;
        Assert.Equal(["inner"], deep.Dirs.Select(d => d.Name));
        Assert.Empty(deep.Files);
    }

    [Fact]
    public void Existence_and_contents_are_read_from_the_archive()
    {
        Assert.True(_fs.FileInfoProvider.Exists(In("2024")).AsDir);
        Assert.True(_fs.FileInfoProvider.Exists(In("2024", "a.jpg")).AsFile);
        Assert.False(_fs.FileInfoProvider.Exists(In("missing.txt")).AsPath);

        using Stream stream = _fs.FileInfoProvider.GetFileStream(In("deep", "inner", "b.txt")).Value;
        Assert.Equal("deep", new StreamReader(stream).ReadToEnd());
    }

    [Fact]
    public void The_archive_is_read_only()
    {
        Assert.False(_fs.FileIoHandler.DeleteFile(In("readme.txt")).IsOk);
        Assert.False(_fs.FileIoHandler.NewDirAt(_zip, "new").IsOk);
        Assert.False(_fs.FileIoHandler.RenameFileAt(In("readme.txt"), "x.txt").IsOk);
    }

    [Fact]
    public void A_file_is_opened_from_a_temporary_copy()
    {
        ValueResult<string> copy = ZipFileSystem.ExtractForOpening(In("readme.txt"));
        Assert.True(copy.IsOk);
        Assert.Equal("hello", File.ReadAllText(copy.Value));
        Assert.NotEqual(_dir, Path.GetDirectoryName(copy.Value));
        File.Delete(copy.Value);
    }
}
