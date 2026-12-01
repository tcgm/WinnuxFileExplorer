using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FileSurfer.Windows.Services.Shell;

/// <summary>
/// The apps Windows recommends for a file type (Explorer's "Open with" submenu), from
/// SHAssocEnumHandlers, and launching a file with one of them.
/// </summary>
[SuppressMessage("Interoperability", "SYSLIB1054", Justification = "COM interop with classic declarations.")]
public static class AssocHandlers
{
    /// <summary>
    /// One app: its identifier (the handler's name, usually the program's path), display name
    /// and whether it is the type's default.
    /// </summary>
    public sealed record Handler(string Id, string Name, bool IsDefault, string? Icon = null);

    [ComImport, Guid("F04061AC-1659-4a3f-A954-775AA57FC083"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAssocHandler
    {
        [PreserveSig] int GetName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int GetUIName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] out string path, out int index);
        [PreserveSig] int IsRecommended();
        [PreserveSig] int MakeDefault([MarshalAs(UnmanagedType.LPWStr)] string description);
        [PreserveSig] int Invoke(nint dataObject);
    }

    [ComImport, Guid("973810ae-9599-4b88-9e4d-6ee98c9552da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumAssocHandlers
    {
        [PreserveSig] int Next(uint count, [MarshalAs(UnmanagedType.Interface)] out IAssocHandler handler, out uint fetched);
    }

    private const int AssocFilterRecommended = 1;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHAssocEnumHandlers(string extension, int filter, out IEnumAssocHandlers handlers);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(int flags, int str, string assoc, string? extra, StringBuilder? output, ref uint outputLength);

    private const int AssocStrFriendlyAppName = 4;

    /// <summary>
    /// Lists the recommended apps for <paramref name="path"/>'s type, the default first.
    /// </summary>
    public static IReadOnlyList<Handler> For(string path)
    {
        string extension = Path.GetExtension(path);
        if (string.IsNullOrEmpty(extension))
            return [];
        string? defaultName = FriendlyDefault(extension);
        List<Handler> found = [];
        foreach (IAssocHandler handler in Enumerate(extension))
        {
            try
            {
                if (handler.GetName(out string id) < 0 || handler.GetUIName(out string name) < 0 || string.IsNullOrWhiteSpace(name))
                    continue;
                if (found.Exists(h => string.Equals(h.Id, id, StringComparison.OrdinalIgnoreCase)))
                    continue;
                string? icon = handler.GetIconLocation(out string iconPath, out int iconIndex) >= 0 && !string.IsNullOrEmpty(iconPath)
                    ? $"{iconPath},{iconIndex}"
                    : null;
                found.Add(new Handler(id, name, string.Equals(name, defaultName, StringComparison.OrdinalIgnoreCase), icon));
            }
            finally
            {
                Marshal.ReleaseComObject(handler);
            }
        }
        found.Sort((a, b) => a.IsDefault == b.IsDefault ? string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase) : a.IsDefault ? -1 : 1);
        return found;
    }

    /// <summary>
    /// Opens <paramref name="path"/> with the app <paramref name="id"/> (from <see cref="For"/>).
    /// </summary>
    public static bool Open(string path, string id, out string? error)
    {
        // The shell's handlers need a single-threaded apartment (the UI thread is one); from any
        // other thread the call runs on a short-lived STA thread.
        if (System.Threading.Thread.CurrentThread.GetApartmentState() != System.Threading.ApartmentState.STA)
        {
            bool opened = false;
            string? staError = null;
            System.Threading.Thread sta = new(() => opened = OpenOnSta(path, id, out staError)) { IsBackground = true };
            sta.SetApartmentState(System.Threading.ApartmentState.STA);
            sta.Start();
            sta.Join();
            error = staError;
            return opened;
        }
        return OpenOnSta(path, id, out error);
    }

    private static bool OpenOnSta(string path, string id, out string? error)
    {
        error = null;
        foreach (IAssocHandler handler in Enumerate(Path.GetExtension(path)))
        {
            try
            {
                if (handler.GetName(out string name) < 0 || !string.Equals(name, id, StringComparison.OrdinalIgnoreCase))
                    continue;
                nint dataObject = WindowsFileProperties.CreateShellDataObject([path], out error);
                if (dataObject == 0)
                    return false;
                try
                {
                    int hr = handler.Invoke(dataObject);
                    if (hr < 0)
                        error = Marshal.GetExceptionForHR(hr)?.Message;
                    return hr >= 0;
                }
                finally
                {
                    Marshal.Release(dataObject);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(handler);
            }
        }
        error = "That app is no longer offered for this type of file.";
        return false;
    }

    private static IEnumerable<IAssocHandler> Enumerate(string extension)
    {
        if (SHAssocEnumHandlers(extension, AssocFilterRecommended, out IEnumAssocHandlers handlers) < 0 || handlers is null)
            yield break;
        try
        {
            while (handlers.Next(1, out IAssocHandler handler, out uint fetched) == 0 && fetched == 1)
                yield return handler;
        }
        finally
        {
            Marshal.ReleaseComObject(handlers);
        }
    }

    private static string? FriendlyDefault(string extension)
    {
        uint length = 0;
        _ = AssocQueryString(0, AssocStrFriendlyAppName, extension, null, null, ref length); // asks for the length
        if (length == 0)
            return null;
        StringBuilder sb = new((int)length);
        return AssocQueryString(0, AssocStrFriendlyAppName, extension, null, sb, ref length) >= 0 ? sb.ToString() : null;
    }
}
