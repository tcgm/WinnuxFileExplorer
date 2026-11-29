using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.FileOperations;
using SkiaSharp;

namespace FileSurfer.Core.Views;

/// <summary>
/// Picture Tools › Slide show: the pictures full screen on black, advancing every few seconds.
/// Click, →, Space or Page Down for the next one; ←, Page Up for the previous; Esc to leave.
/// The right-click menu has Play, Pause, Shuffle, Loop, the speeds, Next, Back and Exit.
/// </summary>
public sealed class SlideShowWindow : Window
{
    private static readonly (string Name, TimeSpan Interval)[] Speeds =
    [
        ("Slow", TimeSpan.FromSeconds(10)),
        ("Medium", TimeSpan.FromSeconds(5)),
        ("Fast", TimeSpan.FromSeconds(3)),
    ];

    private readonly SlideShowList _list;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _error = new()
    {
        Foreground = Brushes.Gray,
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
    };
    private readonly DispatcherTimer _timer;
    private CancellationTokenSource? _loading;
    private int _speed = 1;

    public SlideShowWindow(SlideShowList list)
    {
        _list = list;
        Title = "Slide show";
        Background = Brushes.Black;
        WindowState = WindowState.FullScreen;
        SystemDecorations = SystemDecorations.None;
        Content = new Grid { Children = { _image, _error } };
        Cursor = new Cursor(StandardCursorType.None);

        _timer = new DispatcherTimer { Interval = Speeds[_speed].Interval };
        _timer.Tick += (_, _) => Advance(forward: true);

        KeyDown += OnKeyDown;
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                Advance(forward: true);
        };
        PointerMoved += (_, _) => Cursor = Cursor.Default;
        ContextRequested += (_, _) => Cursor = Cursor.Default;
        ContextMenu = BuildMenu();
        Opened += (_, _) =>
        {
            // Cover the screen even where the window manager ignores full screen.
            if (Screens.ScreenFromWindow(this) is { } screen)
            {
                Position = screen.Bounds.Position;
                Width = screen.Bounds.Width / screen.Scaling;
                Height = screen.Bounds.Height / screen.Scaling;
            }
            Show(_list.Current);
            _timer.Start();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            _loading?.Cancel();
        };
    }

    private ContextMenu BuildMenu()
    {
        ContextMenu menu = new();
        menu.Opening += (_, _) => FillMenu(menu);
        return menu;
    }

    private void FillMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        menu.Items.Add(Item("Play", () => _timer.Start(), _timer.IsEnabled));
        menu.Items.Add(Item("Pause", () => _timer.Stop(), !_timer.IsEnabled));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Shuffle", () => _list.Shuffle(!_list.Shuffled), _list.Shuffled));
        menu.Items.Add(Item("Loop", () => _list.Loop = !_list.Loop, _list.Loop));
        menu.Items.Add(new Separator());
        for (int i = 0; i < Speeds.Length; i++)
        {
            int speed = i;
            menu.Items.Add(Item($"{Speeds[i].Name} speed", () =>
            {
                _speed = speed;
                _timer.Interval = Speeds[speed].Interval;
            }, _speed == i));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Next", () => Advance(forward: true)));
        menu.Items.Add(Item("Back", () => Advance(forward: false)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Exit", Close));
    }

    private static MenuItem Item(string header, Action action, bool isChecked = false)
    {
        MenuItem item = new()
        {
            Header = header,
            ToggleType = isChecked ? MenuItemToggleType.CheckBox : MenuItemToggleType.None,
            IsChecked = isChecked,
        };
        item.Click += (_, _) => action();
        return item;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                break;
            case Key.Right or Key.Down or Key.Space or Key.PageDown or Key.Enter:
                Advance(forward: true);
                break;
            case Key.Left or Key.Up or Key.PageUp or Key.Back:
                Advance(forward: false);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Advance(bool forward)
    {
        bool moved = forward ? _list.Next() : _list.Back();
        if (!moved)
        {
            if (forward)
                Close(); // the end of a show that doesn't loop
            return;
        }
        Show(_list.Current);
        if (_timer.IsEnabled)
        {
            _timer.Stop(); // a manual step restarts the wait
            _timer.Start();
        }
    }

    private async void Show(string path)
    {
        _loading?.Cancel();
        CancellationTokenSource cts = _loading = new CancellationTokenSource();
        PixelSize size = Screens.ScreenFromWindow(this)?.Bounds.Size ?? new PixelSize(1920, 1080);

        Bitmap? bitmap = await Task.Run(() => Load(path, size), cts.Token).ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : null);
        if (cts.IsCancellationRequested)
        {
            bitmap?.Dispose();
            return;
        }

        (_image.Source as IDisposable)?.Dispose();
        _image.Source = bitmap;
        _error.Text = bitmap is null ? $"\"{Path.GetFileName(path)}\" can't be shown." : string.Empty;
    }

    // Decodes at about the screen's size and turns it upright (EXIF orientation).
    internal static Bitmap? Load(string path, PixelSize screen)
    {
        using SKCodec? codec = SKCodec.Create(path);
        if (codec is null)
            return null;

        SKImageInfo info = codec.Info;
        float scale = Math.Min(1f, Math.Max((float)screen.Width / info.Width, (float)screen.Height / info.Height));
        SKSizeI scaled = codec.GetScaledDimensions(scale);
        using SKBitmap decoded = new(new SKImageInfo(scaled.Width, scaled.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        SKCodecResult result = codec.GetPixels(decoded.Info, decoded.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            // Formats without scaled decoding (PNG, GIF...): decode fully.
            using SKBitmap? full = SKBitmap.Decode(codec);
            return full is null ? null : ToBitmap(full, codec.EncodedOrigin);
        }
        return ToBitmap(decoded, codec.EncodedOrigin);
    }

    private static Bitmap ToBitmap(SKBitmap source, SKEncodedOrigin origin)
    {
        using SKBitmap upright = ImageRotation.ApplyOrigin(source, origin);
        using SKData png = upright.Encode(SKEncodedImageFormat.Png, 100);
        using Stream stream = png.AsStream();
        return new Bitmap(stream);
    }
}
