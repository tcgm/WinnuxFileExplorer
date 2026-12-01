using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using FileSurfer.Core.Services.Shell;
using Microsoft.Win32;

namespace FileSurfer.Windows.Services.Shell;

/// <summary>
/// Explorer's document previews in the preview pane: the preview handler registered for the
/// file's type, shown in a native child window. Handlers are only ever created as a separate
/// process (CLSCTX_LOCAL_SERVER: Windows' preview host or the handler's own server), so a
/// handler that crashes or hangs can't take the app down; a handler that can only load inside
/// the app isn't used.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ShellPreviews : IShellPreviews
{
    internal const string PreviewHandlerKey = "{8895b1c6-b41f-4c1c-a562-0d564250836f}";

    public bool CanPreview(string path) => HandlerFor(Path.GetExtension(path)) is not null;

    public IShellPreviewView CreateView(string path) => new PreviewHost(path, HandlerFor(Path.GetExtension(path)));

    /// <summary>
    /// The preview handler registered for <paramref name="extension"/>: on the extension, its
    /// file type, or SystemFileAssociations, as Explorer looks them up.
    /// </summary>
    public static Guid? HandlerFor(string extension)
    {
        if (string.IsNullOrEmpty(extension))
            return null;
        try
        {
            using RegistryKey classes = Registry.ClassesRoot;
            string? progId = classes.OpenSubKey(extension)?.GetValue(null) as string;
            foreach (string key in new[]
            {
                $@"{extension}\ShellEx\{PreviewHandlerKey}",
                progId is null ? "" : $@"{progId}\ShellEx\{PreviewHandlerKey}",
                $@"SystemFileAssociations\{extension}\ShellEx\{PreviewHandlerKey}",
            })
            {
                if (key.Length == 0)
                    continue;
                if (classes.OpenSubKey(key)?.GetValue(null) is string clsid && Guid.TryParse(clsid, out Guid guid))
                    return guid;
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // no access to the association: no preview
        }
        return null;
    }
}

/// <summary>
/// The native window a preview handler draws into, kept the size of the preview pane.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class PreviewHost : NativeControlHost, IShellPreviewView
{
    private readonly string _path;
    private readonly Guid? _clsid;
    private nint _hwnd;
    private IPreviewHandler? _handler;

    public PreviewHost(string path, Guid? clsid)
    {
        _path = path;
        _clsid = clsid;
    }

    public Control Control => this;

    public event Action? Failed;

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        const uint WsChild = 0x40000000, WsVisible = 0x10000000, WsClipChildren = 0x02000000;
        _hwnd = CreateWindowExW(0, "STATIC", null, WsChild | WsVisible | WsClipChildren, 0, 0, 1, 1, parent.Handle, 0, 0, 0);
        if (_hwnd == 0)
            return base.CreateNativeControlCore(parent);
        Avalonia.Threading.Dispatcher.UIThread.Post(StartPreview, Avalonia.Threading.DispatcherPriority.Background);
        return new PlatformHandle(_hwnd, "HWND");
    }

    private void StartPreview()
    {
        if (_hwnd == 0 || _clsid is not { } clsid)
        {
            Failed?.Invoke();
            return;
        }
        try
        {
            // A separate process only (Windows' preview host or the handler's own server).
            Guid iid = typeof(IPreviewHandler).GUID;
            int hr = CoCreateInstance(ref clsid, 0, ClsctxLocalServer, ref iid, out object instance);
            if (hr < 0 || instance is not IPreviewHandler handler)
            {
                Failed?.Invoke();
                return;
            }
            _handler = handler;
            if (!Initialize(handler))
            {
                Release();
                Failed?.Invoke();
                return;
            }
            Rect rect = PixelRect();
            handler.SetWindow(_hwnd, ref rect);
            handler.DoPreview();
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException or IOException)
        {
            Release();
            Failed?.Invoke();
        }
    }

    // Handlers take the file as a stream (works across processes) or by path.
    private bool Initialize(IPreviewHandler handler)
    {
        const uint StgmRead = 0, StgmShareDenyNone = 0x40;
        if (handler is IInitializeWithStream withStream
            && SHCreateStreamOnFileEx(_path, StgmRead | StgmShareDenyNone, 0, false, null, out IStream stream) >= 0)
        {
            try
            {
                withStream.Initialize(stream, StgmRead);
                return true;
            }
            catch (COMException)
            {
                Marshal.ReleaseComObject(stream);
            }
        }
        if (handler is IInitializeWithFile withFile)
        {
            withFile.Initialize(_path, StgmRead);
            return true;
        }
        return false;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_handler is { } handler)
        {
            try
            {
                Rect rect = PixelRect();
                handler.SetRect(ref rect);
            }
            catch (COMException)
            {
                // the previewer went away
            }
        }
    }

    private Rect PixelRect()
    {
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        return new Rect { Right = (int)(Bounds.Width * scale), Bottom = (int)(Bounds.Height * scale) };
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        Release();
        if (_hwnd != 0)
        {
            DestroyWindow(_hwnd);
            _hwnd = 0;
        }
        else
            base.DestroyNativeControlCore(control);
    }

    private void Release()
    {
        if (_handler is null)
            return;
        try
        {
            _handler.Unload();
        }
        catch (COMException)
        {
            // already gone
        }
        Marshal.FinalReleaseComObject(_handler);
        _handler = null;
    }

    private const uint ClsctxLocalServer = 4;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [ComImport, Guid("8895b1c6-b41f-4c1c-a562-0d564250836f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPreviewHandler
    {
        void SetWindow(nint hwnd, ref Rect rect);
        void SetRect(ref Rect rect);
        void DoPreview();
        void Unload();
        void SetFocus();
        void QueryFocus(out nint hwnd);
        [PreserveSig]
        int TranslateAccelerator(nint msg);
    }

    [ComImport, Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IInitializeWithStream
    {
        void Initialize(IStream stream, uint mode);
    }

    [ComImport, Guid("b7d14566-0509-4cce-a71f-0a554233bd9b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IInitializeWithFile
    {
        void Initialize([MarshalAs(UnmanagedType.LPWStr)] string path, uint mode);
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid clsid, nint outer, uint context, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object instance);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateStreamOnFileEx(string file, uint mode, uint attributes, bool create, IStream? template, out IStream stream);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string? windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);
}
