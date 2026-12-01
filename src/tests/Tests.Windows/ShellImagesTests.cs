using FileSurfer.Windows.Models.FileInformation;

namespace Tests.Windows;

/// <summary>
/// File icons from the shell at the size asked for, with transparency kept.
/// </summary>
public sealed class ShellImagesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("winnux-icons-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private static T OnSta<T>(Func<T> work)
    {
        T result = default!;
        Thread thread = new(() => result = work());
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    [Fact]
    public void A_file_icon_comes_at_the_size_asked_with_transparent_corners()
    {
        string file = Path.Combine(_dir, "notes.txt");
        File.WriteAllText(file, "x");

        byte[]? png = OnSta(() => ShellImages.GetPng(file, 96, iconOnly: true));

        Assert.NotNull(png);
        using MemoryStream stream = new(png);
        using System.Drawing.Bitmap image = new(stream);
        Assert.True(image.Width > 32, $"only {image.Width} px wide"); // not the 32 px icon blown up
        Assert.Equal(0, image.GetPixel(0, 0).A); // a corner of the icon is see-through
    }

    [Fact]
    public void A_missing_file_has_no_image() =>
        Assert.Null(OnSta(() => ShellImages.GetPng(Path.Combine(_dir, "gone.txt"), 96, iconOnly: true)));
}
