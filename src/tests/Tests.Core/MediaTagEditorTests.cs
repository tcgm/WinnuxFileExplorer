using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileInformation;
using FileSurfer.Core.Services.FileOperations.Undoable;
using SkiaSharp;

namespace Tests.Core;

public sealed class MediaTagEditorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "winnux-tags-" + Guid.NewGuid().ToString("N"));
    private readonly string _jpg;

    public MediaTagEditorTests()
    {
        Directory.CreateDirectory(_dir);
        _jpg = Path.Combine(_dir, "photo.jpg");
        using SKBitmap bitmap = new(32, 24);
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        using FileStream file = File.Create(_jpg);
        data.SaveTo(file);
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private static string Value(string path, string key) => MediaTagEditor.Read(path).Single(t => t.Key == key).Value;

    [Fact]
    public void Picture_title_and_tags_are_written_and_read_back()
    {
        SimpleResult result = MediaTagEditor.Write(_jpg, new Dictionary<string, string> { ["Title"] = "Beach", ["Tags"] = "sea;  sand" });

        Assert.True(result.IsOk, string.Join(", ", result.Errors));
        Assert.Equal("Beach", Value(_jpg, "Title"));
        Assert.Equal("sea; sand", Value(_jpg, "Tags"));
        Assert.Equal(["Title", "Authors", "Tags", "Comments"], MediaTagEditor.Read(_jpg).Select(t => t.Label));
    }

    [Fact]
    public void Other_files_are_refused()
    {
        string txt = Path.Combine(_dir, "notes.txt");
        File.WriteAllText(txt, "x");
        Assert.False(MediaTagEditor.CanEdit(txt));
        Assert.Empty(MediaTagEditor.Read(txt));
        Assert.False(MediaTagEditor.Write(txt, new Dictionary<string, string> { ["Title"] = "x" }).IsOk);
    }

    [Fact]
    public async Task Undo_puts_the_original_file_back_and_redo_saves_again()
    {
        byte[] original = File.ReadAllBytes(_jpg);
        DateTime originalTime = File.GetLastWriteTimeUtc(_jpg);
        EditMediaTags op = new(_jpg, new Dictionary<string, string> { ["Title"] = "Beach" });

        Assert.True((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal("Beach", Value(_jpg, "Title"));

        Assert.True((await op.UndoAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal(original, File.ReadAllBytes(_jpg));
        Assert.Equal(originalTime, File.GetLastWriteTimeUtc(_jpg));

        Assert.True((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal("Beach", Value(_jpg, "Title"));
    }

    [Fact]
    public async Task Undo_is_refused_when_the_file_changed_since()
    {
        EditMediaTags op = new(_jpg, new Dictionary<string, string> { ["Title"] = "Beach" });
        Assert.True((await op.InvokeAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        File.SetLastWriteTimeUtc(_jpg, DateTime.UtcNow.AddMinutes(5)); // edited elsewhere

        Assert.False((await op.UndoAsync(ProgressReporter.None, CancellationToken.None)).IsOk);
        Assert.Equal("Beach", Value(_jpg, "Title"));
    }
}
