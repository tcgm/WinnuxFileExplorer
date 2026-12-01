using FileSurfer.Core.Services.FileInformation;
using SkiaSharp;

namespace Tests.Core;

public class MediaColumnReaderTests
{
    [Fact]
    public void Reads_picture_dimensions_and_caches_them()
    {
        string dir = Path.Combine(Path.GetTempPath(), "winnux-media-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string png = Path.Combine(dir, "pic.png");
            using (SKBitmap bitmap = new(37, 21))
            using (SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100))
            using (FileStream file = File.Create(png))
                data.SaveTo(file);
            DateTime modified = File.GetLastWriteTimeUtc(png);

            Assert.False(MediaColumnReader.TryGetCached(png, modified, out _));
            MediaInfo info = MediaColumnReader.Read(png, modified);
            Assert.Equal("37 x 21", info.DimensionsText);
            Assert.Equal(string.Empty, info.LengthText);
            Assert.True(MediaColumnReader.TryGetCached(png, modified, out MediaInfo cached));
            Assert.Equal(info, cached);
            Assert.False(MediaColumnReader.TryGetCached(png, modified.AddSeconds(1), out _));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Unreadable_or_other_files_have_no_details()
    {
        string path = Path.Combine(Path.GetTempPath(), "winnux-media-" + Guid.NewGuid().ToString("N") + ".mp3");
        File.WriteAllText(path, "not audio");
        try
        {
            Assert.Equal(MediaInfo.None, MediaColumnReader.Read(path, DateTime.MinValue));
            Assert.False(MediaColumnReader.MayHaveDetails("notes.txt"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Properties_list_a_pictures_dimensions()
    {
        string png = Path.Combine(Path.GetTempPath(), "winnux-media-" + Guid.NewGuid().ToString("N") + ".png");
        using (SKBitmap bitmap = new(64, 48))
        using (SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100))
        using (FileStream file = File.Create(png))
            data.SaveTo(file);
        try
        {
            Assert.Contains(new KeyValuePair<string, string>("Dimensions", "64 x 48"), MediaColumnReader.ReadProperties(png));
            Assert.Empty(MediaColumnReader.ReadProperties("notes.txt"));
        }
        finally
        {
            File.Delete(png);
        }
    }

    [Theory]
    [InlineData(205, "00:03:25")]
    [InlineData(3725, "01:02:05")]
    [InlineData(0, "")]
    public void Length_is_shown_as_hours_minutes_seconds(int seconds, string expected) =>
        Assert.Equal(expected, new MediaInfo(0, 0, TimeSpan.FromSeconds(seconds)).LengthText);
}
