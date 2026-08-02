using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace FileSurfer.Windows.Models.FileInformation;

/// <summary>
/// Processes icon and thumbnail extraction requests on a dedicated STA worker thread.
/// </summary>
internal sealed class IconWorker : IDisposable
{
    [ComImport]
    [Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage([In] SIZE size, [In] SIIGBF flags, [Out] out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;

        public SIZE(int w, int h) { cx = w; cy = h; }
    }

    [Flags]
    private enum SIIGBF : int
    {
        ResizeToFit = 0x00,
        BiggerSizeOk = 0x01,
        MemoryOnly = 0x02,
        IconOnly = 0x04,
        ThumbnailOnly = 0x08,
        InCacheOnly = 0x10,
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object ppv);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    private static readonly Guid ShellItemImageFactoryIid =
        new("BCC18B79-BA16-442F-80C4-8A59C30C463B");

    private static readonly HashSet<string> ThumbnailExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg",
            ".jpeg",
            ".png",
            ".gif",
            ".bmp",
            ".webp",
            ".tiff",
            ".tif",
            ".heic",
            ".heif",
            ".raw",
            ".cr2",
            ".nef",
            ".arw",
            ".dng",
            ".mp4",
            ".mov",
            ".avi",
            ".mkv",
            ".wmv",
            ".pdf",
        };

    private sealed class IconRequest
    {
        public string Path { get; }
        public int Size { get; }
        public TaskCompletionSource<Bitmap?> Completion { get; }

        public IconRequest(string path, int size)
        {
            Path = path;
            Size = size;
            Completion = new TaskCompletionSource<Bitmap?>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
        }
    }

    private readonly BlockingCollection<IconRequest> _queue = new();
    private readonly Thread _thread;
    private bool _disposing = false;

    /// <summary>
    /// Initializes a new instance of the <see cref="IconWorker"/> class.
    /// </summary>
    public IconWorker()
    {
        Thread thread = new(ThreadMain) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _thread = thread;
    }

    /// <summary>
    /// Queues a file path for icon or thumbnail extraction at the specified pixel size.
    /// </summary>
    public Task<Bitmap?> Enqueue(string path, int size)
    {
        if (_disposing || _queue.IsAddingCompleted)
            return Task.FromResult<Bitmap?>(null);

        IconRequest request = new(path, size);
        try
        {
            _queue.Add(request);
            return request.Completion.Task;
        }
        catch
        {
            return Task.FromResult<Bitmap?>(null);
        }
    }

    private void ThreadMain()
    {
        foreach (IconRequest request in _queue.GetConsumingEnumerable())
            try
            {
                Bitmap? icon = ExtractIcon(request.Path, request.Size);
                request.Completion.SetResult(icon);
            }
            catch (Exception ex)
            {
                request.Completion.SetException(ex);
            }
    }

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static bool IsLocalFile(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        if (!Path.IsPathRooted(path)) return false;
        // Reject alternate data stream notation (colon after drive-letter colon at index 1)
        if (path.IndexOf(':', 2) >= 0) return false;
        try
        {
            string full = Path.GetFullPath(path);
            if (ReservedNames.Contains(Path.GetFileNameWithoutExtension(full)))
                return false;
            return File.Exists(full);
        }
        catch { return false; }
    }

    private static Bitmap? ExtractIcon(string path, int size)
    {
        if (!IsLocalFile(path))
            return null;

        string ext = Path.GetExtension(path);
        if (ThumbnailExtensions.Contains(ext))
            return ExtractThumbnail(path, size) ?? ExtractAssociatedIcon(path);

        return ExtractAssociatedIcon(path);
    }

    private static Bitmap? ExtractThumbnail(string path, int size)
    {
        try
        {
            Guid iid = ShellItemImageFactoryIid;
            int hr = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out object raw);
            if (hr != 0 || raw is not IShellItemImageFactory factory)
                return null;

            SIZE shellSize = new(size, size);
            hr = factory.GetImage(shellSize, SIIGBF.ResizeToFit, out IntPtr hBitmap);
            if (hr != 0 || hBitmap == IntPtr.Zero)
                return null;

            try
            {
                using System.Drawing.Bitmap gdiBitmap = System.Drawing.Image.FromHbitmap(hBitmap);
                using MemoryStream stream = new();
                gdiBitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                stream.Position = 0;
                return new Bitmap(stream);
            }
            finally
            {
                DeleteObject(hBitmap);
            }
        }
        catch
        {
            return null;
        }
    }

    private static Bitmap? ExtractAssociatedIcon(string path)
    {
        try
        {
            using System.Drawing.Icon? icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is null)
                return null;

            using System.Drawing.Bitmap winBitmap = icon.ToBitmap();
            using MemoryStream stream = new();
            winBitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
            stream.Position = 0;
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _disposing = true;
        _queue.CompleteAdding();
        _thread.Join();
        _queue.Dispose();
    }
}
