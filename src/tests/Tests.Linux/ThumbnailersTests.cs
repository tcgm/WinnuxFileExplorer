using FileSurfer.Linux.Models.FileInformation;

namespace Tests.Linux;

public sealed class ThumbnailersTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-thumbnailers-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    private const string Evince = """
        [Thumbnailer Entry]
        TryExec=evince-thumbnailer
        Exec=evince-thumbnailer -s %s %u %o
        MimeType=application/pdf;application/x-bzpdf;
        """;

    [Fact]
    public void Parses_the_entry_group()
    {
        Thumbnailers.Entry entry = Thumbnailers.Parse(Evince)!;
        Assert.Equal("evince-thumbnailer -s %s %u %o", entry.Exec);
        Assert.Equal("evince-thumbnailer", entry.TryExec);
        Assert.Equal(["application/pdf", "application/x-bzpdf"], entry.MimeTypes);
        Assert.Null(Thumbnailers.Parse("[Desktop Entry]\nExec=x\nMimeType=a/b;"));
    }

    private Thumbnailers LoadWith(string name, string text, params string[] installed)
    {
        string dir = Directory.CreateDirectory(Path.Combine(_root, "share", "thumbnailers")).FullName;
        File.WriteAllText(Path.Combine(dir, name), text);
        return Thumbnailers.Load([Path.Combine(_root, "share")], p => installed.Contains(p));
    }

    [Fact]
    public void Expands_size_uri_input_and_output()
    {
        Thumbnailers t = LoadWith("evince.thumbnailer", Evince, "evince-thumbnailer");
        var command = t.Command("application/pdf", "/home/ana/my doc.pdf", "/tmp/out.png", 256)!.Value;
        Assert.Equal("evince-thumbnailer", command.Program);
        Assert.Equal(["-s", "256", "file:///home/ana/my%20doc.pdf", "/tmp/out.png"], command.Args);
        Assert.Null(t.Command("image/png", "/a.png", "/o.png", 128));
    }

    [Fact]
    public void Thumbnailers_whose_program_is_missing_are_skipped()
    {
        Thumbnailers t = LoadWith("evince.thumbnailer", Evince);
        Assert.False(t.Handles("application/pdf"));
    }

    [Theory]
    [InlineData("application-pdf", "application/pdf")]
    [InlineData("application-vnd.oasis.opendocument.text", "application/vnd.oasis.opendocument.text")]
    [InlineData("x-content-image-dcf", "x-content/image-dcf")]
    [InlineData("image/png", "image/png")]
    public void Reads_icon_name_mime_types(string iconForm, string mime) =>
        Assert.Equal(mime, Thumbnailers.ToMimeType(iconForm));
}
