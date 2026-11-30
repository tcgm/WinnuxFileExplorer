using FileSurfer.Core.Models;

namespace Tests.Core;

public class MediaDetailsTests
{
    [Fact]
    public void Song_details_from_ffprobe()
    {
        const string json = """
            {
              "streams": [
                { "codec_type": "audio", "sample_rate": "44100", "channels": 2 },
                { "codec_type": "video", "width": 500, "height": 500, "disposition": { "attached_pic": 1 } }
              ],
              "format": { "duration": "185.4", "bit_rate": "320000",
                "tags": { "title": "Song", "ARTIST": "Ana", "album": "Live", "date": "2024-05-01", "track": "3/12" } }
            }
            """;
        var props = MediaDetails.FromFfprobe(json).Select(p => $"{p.Name}={p.Value}").ToArray();
        Assert.Equal(
            ["Title=Song", "Contributing artists=Ana", "Album=Live", "Year=2024", "#=3", "Length=03:05", "Bit rate=320kbps", "Channels=2 (stereo)", "Audio sample rate=44.1 kHz"],
            props
        );
    }

    [Fact]
    public void Video_details_from_ffprobe()
    {
        const string json = """
            { "streams": [ { "codec_type": "video", "width": 1920, "height": 1080, "avg_frame_rate": "30000/1001" } ],
              "format": { "duration": "3725", "bit_rate": "5000000" } }
            """;
        var props = MediaDetails.FromFfprobe(json).ToDictionary(p => p.Name, p => p.Value);
        Assert.Equal("1:02:05", props["Length"]);
        Assert.Equal("1920", props["Frame width"]);
        Assert.Equal("29.97 frames/second", props["Frame rate"]);
        Assert.Equal("5000kbps", props["Total bitrate"]);
    }

    [Fact]
    public void Non_media_gives_nothing() =>
        Assert.Empty(MediaDetails.FromFfprobe("""{ "streams": [], "format": { "duration": "1" } }"""));
}
