using System;
using System.Diagnostics.CodeAnalysis;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace FileSurfer.Windows.Models.FileInformation;

/// <summary>
/// Images from the Windows shell (IShellItemImageFactory) as PNG bytes: a file's icon at the
/// size asked for (crisp, unlike the 32 px associated icon) or its thumbnail. Call on an STA
/// thread.
/// </summary>
[SuppressMessage("Interoperability", "SYSLIB1054", Justification = "COM interop with classic declarations.")]
public static class ShellImages
{
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(Size size, int flags, out nint hBitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Size(int cx, int cy)
    {
        public int Cx = cx;
        public int Cy = cy;
    }

    private const int ResizeToFit = 0x00;
    private const int IconOnly = 0x04;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindingContext, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object item);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint handle);

    /// <summary>
    /// The file's icon (<paramref name="iconOnly"/>) or thumbnail, at most
    /// <paramref name="size"/> pixels, as a PNG with transparency; null if the shell has none.
    /// </summary>
    public static byte[]? GetPng(string path, int size, bool iconOnly)
    {
        try
        {
            Guid iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(path, 0, ref iid, out object raw) != 0 || raw is not IShellItemImageFactory factory)
                return null;
            try
            {
                if (factory.GetImage(new Size(size, size), iconOnly ? IconOnly : ResizeToFit, out nint hBitmap) != 0 || hBitmap == 0)
                    return null;
                try
                {
                    return ToPng(hBitmap);
                }
                finally
                {
                    DeleteObject(hBitmap);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
            }
        }
        catch (Exception ex) when (ex is COMException or ExternalException or ArgumentException or InvalidCastException)
        {
            return null;
        }
    }

    // FromHbitmap drops the alpha channel; the shell's bitmap is a 32-bit DIB with premultiplied
    // alpha, so its pixels are read again as PARGB to keep icons' transparent edges.
    private static byte[] ToPng(nint hBitmap)
    {
        using System.Drawing.Bitmap opaque = System.Drawing.Image.FromHbitmap(hBitmap);
        System.Drawing.Rectangle rect = new(0, 0, opaque.Width, opaque.Height);
        BitmapData data = opaque.LockBits(rect, ImageLockMode.ReadOnly, opaque.PixelFormat);
        try
        {
            using MemoryStream stream = new();
            if (System.Drawing.Image.GetPixelFormatSize(opaque.PixelFormat) == 32)
            {
                using System.Drawing.Bitmap withAlpha = new(opaque.Width, opaque.Height, data.Stride, PixelFormat.Format32bppPArgb, data.Scan0);
                withAlpha.Save(stream, ImageFormat.Png);
            }
            else
                opaque.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }
        finally
        {
            opaque.UnlockBits(data);
        }
    }
}
