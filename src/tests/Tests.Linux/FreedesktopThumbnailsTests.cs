using FileSurfer.Linux.Models.FileInformation;

namespace Tests.Linux;

public sealed class FreedesktopThumbnailsTests : IDisposable
{
    // The smallest valid PNG: 1x1 transparent pixel.
    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="
    );

    private readonly string _root = Directory.CreateTempSubdirectory("winnux-thumbs-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Cache_names_follow_the_spec_example() =>
        Assert.EndsWith(
            Path.Combine("normal", "c6ee772d9e49320e97ec29a7eb5b1697.png"),
            new FreedesktopThumbnails("/cache").CachePath("file:///home/jens/photos/me.png", "normal")
        );

    [Theory]
    [InlineData("/home/a/My Photos/été.jpg", "file:///home/a/My%20Photos/%C3%A9t%C3%A9.jpg")]
    [InlineData("/tmp/a#b%c?.png", "file:///tmp/a%23b%25c%3F.png")]
    [InlineData("/tmp/(1)+[2]!.png", "file:///tmp/(1)+%5B2%5D!.png")]
    public void File_uris_are_escaped_like_glib(string path, string uri) =>
        Assert.Equal(uri, FreedesktopThumbnails.FileUri(path));

    [Theory]
    [InlineData(48, "normal")]
    [InlineData(128, "normal")]
    [InlineData(200, "large")]
    [InlineData(5000, "xx-large")]
    public void Size_classes(int size, string dir) => Assert.Equal(dir, FreedesktopThumbnails.SizeClassFor(size).Dir);

    [Fact]
    public void Text_chunks_round_trip_and_keep_the_png_valid()
    {
        byte[] tagged = FreedesktopThumbnails.AddTextChunks(TinyPng, [("Thumb::URI", "file:///x"), ("Thumb::MTime", "42")]);

        Dictionary<string, string> text = FreedesktopThumbnails.ReadTextChunks(tagged);
        Assert.Equal("file:///x", text["Thumb::URI"]);
        Assert.Equal("42", text["Thumb::MTime"]);
        Assert.EndsWith("IEND", System.Text.Encoding.ASCII.GetString(tagged, tagged.Length - 8, 4));
    }

    [Fact]
    public void Written_thumbnails_are_read_back_until_the_file_changes()
    {
        if (OperatingSystem.IsWindows())
            return;

        string image = Path.Combine(_root, "photo.png");
        File.WriteAllBytes(image, TinyPng);
        File.SetLastWriteTimeUtc(image, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        FreedesktopThumbnails cache = new(Path.Combine(_root, "thumbnails"));

        cache.Write(image, 128, TinyPng);
        Assert.NotNull(cache.TryRead(image, 64));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(cache.CachePath(FreedesktopThumbnails.FileUri(image), "normal")));

        File.SetLastWriteTimeUtc(image, new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Null(cache.TryRead(image, 64)); // stale
    }

    [Fact]
    public void A_larger_class_can_serve_a_small_request_but_not_the_reverse()
    {
        if (OperatingSystem.IsWindows())
            return;

        string image = Path.Combine(_root, "photo.png");
        File.WriteAllBytes(image, TinyPng);
        FreedesktopThumbnails cache = new(Path.Combine(_root, "thumbnails"));

        cache.Write(image, 256, TinyPng); // "large"
        Assert.NotNull(cache.TryRead(image, 64));
        Assert.Null(cache.TryRead(image, 400));
    }

    [Fact]
    public void Failures_are_recorded_in_the_fail_directory_until_the_file_changes()
    {
        if (OperatingSystem.IsWindows())
            return;

        string doc = Path.Combine(_root, "broken.pdf");
        File.WriteAllText(doc, "not a pdf");
        File.SetLastWriteTimeUtc(doc, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        string thumbs = Path.Combine(_root, "thumbnails");
        FreedesktopThumbnails cache = new(thumbs);
        Assert.False(cache.HasFailed(doc));

        cache.WriteFailure(doc);
        Assert.True(cache.HasFailed(doc));
        string marker = cache.CachePath(FreedesktopThumbnails.FileUri(doc), Path.Combine("fail", FreedesktopThumbnails.FailAppDir));
        Assert.True(File.Exists(marker));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.Combine(thumbs, "fail")));
        Assert.Null(cache.TryRead(doc, 128)); // a failure isn't a thumbnail

        File.SetLastWriteTimeUtc(doc, new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.False(cache.HasFailed(doc)); // changed, so worth another try
    }

    [Fact]
    public void Gnome_failures_are_honoured()
    {
        if (OperatingSystem.IsWindows())
            return;

        string doc = Path.Combine(_root, "broken.pdf");
        File.WriteAllText(doc, "not a pdf");
        FreedesktopThumbnails cache = new(Path.Combine(_root, "thumbnails"));
        string uri = FreedesktopThumbnails.FileUri(doc);
        string mtime = new DateTimeOffset(File.GetLastWriteTimeUtc(doc)).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        string marker = cache.CachePath(uri, Path.Combine("fail", "gnome-thumbnail-factory"));
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllBytes(marker, FreedesktopThumbnails.AddTextChunks(TinyPng, [("Thumb::URI", uri), ("Thumb::MTime", mtime)]));

        Assert.True(cache.HasFailed(doc));
    }
}
