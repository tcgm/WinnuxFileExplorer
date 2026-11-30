using System.Text;
using FileSurfer.Core.Services.FileOperations;

namespace Tests.Core;

public class ClipboardIntentTests
{
    [Fact]
    public void Gnome_payload_names_the_intent_then_the_uris()
    {
        string path = OperatingSystem.IsWindows() ? @"C:\a b\c.txt" : "/a b/c.txt";
        string text = Encoding.UTF8.GetString(ClipboardIntent.Gnome([path], cut: true));
        Assert.Equal("cut\n" + new Uri(path).AbsoluteUri, text);
        Assert.Contains("%20", text);
        Assert.StartsWith("copy\n", Encoding.UTF8.GetString(ClipboardIntent.Gnome([path], cut: false)));
    }

    [Fact]
    public void Reads_each_format()
    {
        Assert.True(ClipboardIntent.IsCut(Encoding.UTF8.GetBytes("cut\nfile:///a"), null, null));
        Assert.False(ClipboardIntent.IsCut(Encoding.UTF8.GetBytes("copy\nfile:///a"), null, null));
        Assert.True(ClipboardIntent.IsCut(null, Encoding.ASCII.GetBytes("1"), null));
        Assert.False(ClipboardIntent.IsCut(null, Encoding.ASCII.GetBytes("0"), null));
        Assert.True(ClipboardIntent.IsCut(null, null, BitConverter.GetBytes(2)));
        Assert.False(ClipboardIntent.IsCut(null, null, BitConverter.GetBytes(5)));
        Assert.Null(ClipboardIntent.IsCut(null, null, null));
    }

    [Fact]
    public void Round_trips() =>
        Assert.True(ClipboardIntent.IsCut(ClipboardIntent.Gnome([Path.GetFullPath("x")], true), ClipboardIntent.Kde(true), ClipboardIntent.Windows(true)));
}
