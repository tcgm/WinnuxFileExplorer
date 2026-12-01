using System;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Core.ViewModels;

namespace FileSurfer.Windows.Services.Shell;

/// <summary>
/// Provides Windows shell dialogs for file properties and "Open with" operations.
/// </summary>
public class WindowsFileProperties : IFileProperties
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct ShellExecuteInfo
    {
        public int cbSize;
        public uint fMask;
        public nint hwnd;

        [MarshalAs(UnmanagedType.LPTStr)]
        public string lpVerb;

        [MarshalAs(UnmanagedType.LPTStr)]
        public string lpFile;

        [MarshalAs(UnmanagedType.LPTStr)]
        public string lpParameters;

        [MarshalAs(UnmanagedType.LPTStr)]
        public string lpDirectory;
        public int nShow;
        public nint hInstApp;
        public nint lpIDList;

        [MarshalAs(UnmanagedType.LPTStr)]
        public string lpClass;
        public nint hkeyClass;
        public uint dwHotKey;
        public nint hIcon;
        public nint hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [SuppressMessage(
        "Interoperability",
        "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time",
        Justification = "Wrong suggestion."
    )]
    [SuppressMessage(
        "CodeQuality",
        "IDE0079:Remove unnecessary suppression",
        Justification = "It is necessary."
    )]
    private static extern bool ShellExecuteEx(ref ShellExecuteInfo lpExecInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [SuppressMessage(
        "Interoperability",
        "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time",
        Justification = "Wrong suggestion."
    )]
    [SuppressMessage(
        "CodeQuality",
        "IDE0079:Remove unnecessary suppression",
        Justification = "It is necessary."
    )]
    private static extern bool SHObjectProperties(nint hwnd, uint objectType, string objectName, string? propertyPage);

    private const uint ShopFilePath = 0x2;

    public bool HasPropertiesPage(string page) => page is "Security" or "Sharing";

    public IResult ShowFileProperties(FileSystemEntryViewModel entry, string page) =>
        SHObjectProperties(0, ShopFilePath, entry.PathToEntry, page)
            ? SimpleResult.Ok()
            : SimpleResult.Error($"The {page} page couldn't be opened for \"{entry.Name}\".");

    // Several items: Explorer's combined sheet ("3 files, 2 folders", total size, shared
    // attributes), from the shell's own SHMultiFileProperties.
    public IResult ShowMultipleProperties(System.Collections.Generic.IReadOnlyList<FileSystemEntryViewModel> entries)
    {
        if (entries.Count == 1)
            return ShowFileProperties(entries[0]);
        nint dataObject = CreateShellDataObject([.. System.Linq.Enumerable.Select(entries, e => e.PathToEntry)], out string? error);
        if (dataObject == 0)
            return SimpleResult.Error(error ?? "The Properties sheet couldn't be opened.");
        try
        {
            int hr = SHMultiFileProperties(dataObject, 0);
            return hr >= 0 ? SimpleResult.Ok() : SimpleResult.Error(Marshal.GetExceptionForHR(hr)?.Message ?? "The Properties sheet couldn't be opened.");
        }
        finally
        {
            Marshal.Release(dataObject);
        }
    }

    /// <summary>
    /// A shell data object (IDataObject) for <paramref name="paths"/>, as Explorer hands to
    /// shell dialogs; 0 with <paramref name="error"/> when a path can't be resolved. The caller
    /// releases it.
    /// </summary>
    public static nint CreateShellDataObject(string[] paths, out string? error)
    {
        error = null;
        nint[] pidls = new nint[paths.Length];
        nint parent = 0;
        try
        {
            for (int i = 0; i < paths.Length; i++)
            {
                int hr = SHParseDisplayName(paths[i], 0, out pidls[i], 0, out _);
                if (hr < 0)
                {
                    error = $"\"{paths[i]}\" couldn't be found.";
                    return 0;
                }
            }
            // As Explorer builds it: the folder's ID and each item's ID relative to it (the items
            // of a selection share one folder).
            string? folder = System.IO.Path.GetDirectoryName(paths[0].TrimEnd('\\', '/'));
            if (folder is null || SHParseDisplayName(folder, 0, out parent, 0, out _) < 0)
            {
                error = $"The folder of \"{paths[0]}\" couldn't be found.";
                return 0;
            }
            nint[] children = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(pidls, ILFindLastID));
            Guid iidDataObject = new("0000010e-0000-0000-C000-000000000046");
            int created = SHCreateDataObject(parent, (uint)children.Length, children, 0, ref iidDataObject, out nint dataObject);
            if (created < 0)
            {
                error = Marshal.GetExceptionForHR(created)?.Message;
                return 0;
            }
            return dataObject;
        }
        finally
        {
            foreach (nint pidl in pidls)
                if (pidl != 0)
                    Marshal.FreeCoTaskMem(pidl); // ILFree
            if (parent != 0)
                Marshal.FreeCoTaskMem(parent);
        }
    }

    [DllImport("shell32.dll")]
    [SuppressMessage("Interoperability", "SYSLIB1054", Justification = "Matches the file's other imports.")]
    private static extern nint ILFindLastID(nint pidl);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [SuppressMessage("Interoperability", "SYSLIB1054", Justification = "Matches the file's other imports.")]
    private static extern int SHParseDisplayName(string name, nint bindingContext, out nint pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    [SuppressMessage("Interoperability", "SYSLIB1054", Justification = "Matches the file's other imports.")]
    private static extern int SHCreateDataObject(nint pidlFolder, uint cidl, nint[] apidl, nint innerDataObject, ref Guid riid, out nint dataObject);

    [DllImport("shell32.dll")]
    [SuppressMessage("Interoperability", "SYSLIB1054", Justification = "Matches the file's other imports.")]
    private static extern int SHMultiFileProperties(nint dataObject, uint flags);

    // Explorer's "Open with" submenu: the apps Windows recommends for the type.
    public System.Collections.Generic.IReadOnlyList<FileSurfer.Core.Views.Dialogs.OpenWithChoice> GetOpenWithApps(IFileSystemEntry entry)
    {
        if (entry is not FileEntry)
            return [];
        try
        {
            return [.. System.Linq.Enumerable.Select(AssocHandlers.For(entry.PathToEntry), h => new FileSurfer.Core.Views.Dialogs.OpenWithChoice(h.Id, h.Name, h.IsDefault, h.Icon))];
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return [];
        }
    }

    public IResult OpenWithApp(IFileSystemEntry entry, FileSurfer.Core.Views.Dialogs.OpenWithChoice app) =>
        AssocHandlers.Open(entry.PathToEntry, app.Id, out string? error)
            ? SimpleResult.Ok()
            : SimpleResult.Error(error ?? $"\"{entry.Name}\" couldn't be opened with {app.Name}.");

    public IResult ShowFileProperties(FileSystemEntryViewModel entry)
    {
        ShellExecuteInfo info = new();
        info.cbSize = Marshal.SizeOf(info);
        info.lpVerb = "properties";
        info.lpFile = entry.PathToEntry;
        info.nShow = 0;
        info.fMask = 0x0000000C;

        return ShellExecuteEx(ref info)
            ? SimpleResult.Ok()
            : SimpleResult.Error(new Win32Exception(Marshal.GetLastWin32Error()).Message);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [SuppressMessage(
        "Interoperability",
        "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time",
        Justification = "Wrong suggestion."
    )]
    [SuppressMessage(
        "CodeQuality",
        "IDE0079:Remove unnecessary suppression",
        Justification = "It is necessary."
    )]
    private static extern int SHOpenWithDialog(nint hwndParent, ref OpenAsInfo oOAI);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenAsInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string cszFile;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? cszClass;

        public OpenAsStyle oaifInFlags;
    }

    [Flags]
    [SuppressMessage("ReSharper", "UnusedMember.Local")]
    private enum OpenAsStyle
    {
        // Show "always use this app" checkbox
        AllowRegistration = 0x01,

        // Register the extension if user confirms
        RegisterExt = 0x02,

        // Execute the file after the user picks an app
        Exec = 0x04,

        // Always register, even if user cancels
        ForceRegistration = 0x08,

        // Hide the "always use" checkbox
        HideRegistration = 0x20,

        // For URL protocols instead of file extensions
        UrlProtocol = 0x40,

        // Treat cszFile as a URI
        FileIsUri = 0x80,
    }

    public IResult ShowOpenAsDialog(IFileSystemEntry entry)
    {
        OpenAsInfo info = new()
        {
            cszFile = entry.PathToEntry,
            cszClass = null,
            oaifInFlags =
                OpenAsStyle.AllowRegistration | OpenAsStyle.RegisterExt | OpenAsStyle.Exec,
        };

        try
        {
            int hr = SHOpenWithDialog(nint.Zero, ref info);
            return hr == 0
                ? SimpleResult.Ok()
                : SimpleResult.Error(Marshal.GetExceptionForHR(hr)?.Message ?? $"HRESULT {hr}");
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    public bool SupportsOpenAs(IFileSystemEntry entry) => entry is FileEntry;
}
