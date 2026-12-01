using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia.Threading;
using FileSurfer.Core.Extensions;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.FileOperations.Undoable;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Core.ViewModels;
using FileSurfer.Core.Views.Dialogs;
using Mono.Unix;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// Displays Linux file properties using Unix metadata and a platform-specific properties view model.
/// </summary>
public class LinuxFileProperties : IFileProperties
{
    private readonly IPropertiesVmFactory _vmFactory;

    /// <summary>
    /// Creates a Linux file properties handler with the provided properties view model factory.
    /// </summary>
    public LinuxFileProperties(IPropertiesVmFactory vmFactory) => _vmFactory = vmFactory;

    public bool HasPropertiesPage(string page) => page == "Security";

    public IResult ShowFileProperties(FileSystemEntryViewModel entry, string page) =>
        ShowWithTab(entry, page == "Security" ? "Permissions" : null);

    public IResult ShowFileProperties(FileSystemEntryViewModel entry) => ShowWithTab(entry, null);

    public IResult ShowFileProperties(FileSystemEntryViewModel entry, Action<IUndoableFileOperation> recordUndo) =>
        ShowWithTab(entry, null, recordUndo);

    // Several items: one sheet with their combined size and counts, as Explorer's.
    public IResult ShowMultipleProperties(IReadOnlyList<FileSystemEntryViewModel> entries)
    {
        if (entries.Count == 1)
            return ShowFileProperties(entries[0]);

        FileSystemEntryViewModel first = entries[0];
        string[] paths = entries.Select(e => e.PathToEntry).ToArray();
        MultiSelection multiple = MultiSelection.Describe(entries.Select(e => (e.PathToEntry, e.IsDirectory, e.Type)).ToArray());
        PropertiesWindowViewModel vm = new(first, "rwxr-xr-x")
        {
            Multiple = multiple,
            Size = "Calculating...",
            Measure = ct =>
            {
                long bytes = 0, onDisk = 0;
                int files = 0, folders = 0;
                foreach (string path in paths)
                {
                    SizeMeasurement m = LinuxPropertiesVmFactory.MeasureTree(path, ct);
                    bytes += m.Bytes;
                    onDisk += m.BytesOnDisk ?? 0;
                    files += m.Files;
                    folders += m.Folders;
                }
                // The selected folders count too, as in Explorer.
                return new SizeMeasurement(bytes, onDisk, files, folders + entries.Count(e => e.IsDirectory));
            },
            DateCreated = DateTime.Now,
            DateAccessed = DateTime.Now,
            DateModified = DateTime.Now,
            Owner = string.Empty,
        };
        vm.Show();
        return SimpleResult.Ok();
    }

    private IResult ShowWithTab(FileSystemEntryViewModel entry, string? tab, Action<IUndoableFileOperation>? recordUndo = null)
    {
        ValueResult<FileSystemInfo> infoResult = GetFileSystemInfo(entry);
        UnixFileInfo unixInfo = new(entry.PathToEntry);
        ValueResult<string> permsResult = GetPermissions(unixInfo);
        ValueResult<string> ownerResult = GetOwner(unixInfo);

        if (ResultExtensions.FirstError(infoResult, permsResult, ownerResult) is IResult result)
            return result;

        IDisplayable propertiesVm = _vmFactory.GetPropertiesVm(
            entry,
            new LinuxEntryDetails(
                infoResult.Value,
                permsResult.Value,
                ownerResult.Value,
                CanChangePermissions(unixInfo),
                entry.IsDirectory ? null : DefaultAppName(entry.PathToEntry),
                tab,
                recordUndo,
                GroupName(unixInfo),
                CanChangePermissions(unixInfo) ? LinuxPropertiesVmFactory.UserGroups() : null
            )
        );
        propertiesVm.Show();
        return SimpleResult.Ok();
    }

    // chmod is allowed for the file's owner and for root.
    private static bool CanChangePermissions(UnixFileInfo unixInfo)
    {
        try
        {
            uint euid = Mono.Unix.Native.Syscall.geteuid();
            return euid == 0 || euid == unixInfo.OwnerUserId;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string? DefaultAppName(string path)
    {
        try
        {
            string mime = QueryMimeType(path);
            return DesktopAppDatabase.LoadFromSystem().DefaultFor(mime)?.Name;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static ValueResult<FileSystemInfo> GetFileSystemInfo(FileSystemEntryViewModel entry)
    {
        try
        {
            FileSystemInfo info = entry.IsDirectory
                ? new DirectoryInfo(entry.PathToEntry)
                : new FileInfo(entry.PathToEntry);
            return info.OkResult();
        }
        catch (Exception ex)
        {
            return ValueResult<FileSystemInfo>.Error(ex.Message);
        }
    }

    private static string? GroupName(UnixFileInfo unixInfo)
    {
        try
        {
            return unixInfo.OwnerGroup?.GroupName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static ValueResult<string> GetOwner(UnixFileInfo unixInfo)
    {
        string user;
        string group;
        try
        {
            user =
                unixInfo.OwnerUser?.UserName
                ?? unixInfo.OwnerUserId.ToString(CultureInfo.InvariantCulture);
            group =
                unixInfo.OwnerGroup?.GroupName
                ?? unixInfo.OwnerGroupId.ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            return ValueResult<string>.Error(ex.Message);
        }
        return (user == group ? user : $"{user}:{group}").OkResult();
    }

    private static ValueResult<string> GetPermissions(UnixFileInfo unixInfo)
    {
        FileAccessPermissions perms;
        try
        {
            perms = unixInfo.FileAccessPermissions;
        }
        catch (Exception ex)
        {
            return ValueResult<string>.Error(ex.Message);
        }
        char[] p = new char[9];

        p[0] = (perms & FileAccessPermissions.UserRead) != 0 ? 'r' : '-';
        p[1] = (perms & FileAccessPermissions.UserWrite) != 0 ? 'w' : '-';
        p[2] = (perms & FileAccessPermissions.UserExecute) != 0 ? 'x' : '-';

        p[3] = (perms & FileAccessPermissions.GroupRead) != 0 ? 'r' : '-';
        p[4] = (perms & FileAccessPermissions.GroupWrite) != 0 ? 'w' : '-';
        p[5] = (perms & FileAccessPermissions.GroupExecute) != 0 ? 'x' : '-';

        p[6] = (perms & FileAccessPermissions.OtherRead) != 0 ? 'r' : '-';
        p[7] = (perms & FileAccessPermissions.OtherWrite) != 0 ? 'w' : '-';
        p[8] = (perms & FileAccessPermissions.OtherExecute) != 0 ? 'x' : '-';

        return new string(p).OkResult();
    }

    public bool SupportsOpenAs(IFileSystemEntry entry) => entry is FileEntry;

    // Explorer's "Open with": the apps registered for the file's type (freedesktop.org .desktop
    // files and mimeapps.list), the default first, with "Always use this app".
    public IResult ShowOpenAsDialog(IFileSystemEntry entry)
    {
        string path = entry.PathToEntry;
        string mime = QueryMimeType(path);
        DesktopAppDatabase apps = DesktopAppDatabase.LoadFromSystem();
        string? defaultId = apps.DefaultFor(mime)?.Id;

        OpenWithChoice ToChoice(DesktopEntry app) => new(app.Id, app.Name, app.Id == defaultId, app.Icon);

        Dispatcher.UIThread.Post(() =>
            new OpenWithWindow(
                path,
                apps.AppsFor(mime).Select(ToChoice).ToList(),
                () => apps.AllApps().Select(ToChoice).ToList(),
                (choice, always) => OpenWith(apps, choice, path, mime, always)
            ).Show()
        );
        return SimpleResult.Ok();
    }

    /// <summary>
    /// Properties' "Change...": picks the default app for the file's type (<c>xdg-mime
    /// default</c>) without opening the file, then reports the chosen app's name.
    /// </summary>
    public static void ShowChangeDefaultDialog(string path, Avalonia.Controls.Window owner, Action<string> changed)
    {
        string mime = QueryMimeType(path);
        DesktopAppDatabase apps = DesktopAppDatabase.LoadFromSystem();
        string? defaultId = apps.DefaultFor(mime)?.Id;

        OpenWithChoice ToChoice(DesktopEntry app) => new(app.Id, app.Name, app.Id == defaultId, app.Icon);

        new OpenWithWindow(
            path,
            apps.AppsFor(mime).Select(ToChoice).ToList(),
            () => apps.AllApps().Select(ToChoice).ToList(),
            (choice, _) =>
            {
                if (apps.Find(choice.Id) is not { } app)
                    return;
                RunQuietly("xdg-mime", "default", app.Id, mime);
                changed(app.Name);
            },
            changeDefault: true
        ).ShowDialog(owner);
    }

    public IReadOnlyList<OpenWithChoice> GetOpenWithApps(IFileSystemEntry entry)
    {
        if (entry is not FileEntry)
            return [];
        string mime = QueryMimeType(entry.PathToEntry);
        DesktopAppDatabase apps = DesktopAppDatabase.LoadFromSystem();
        string? defaultId = apps.DefaultFor(mime)?.Id;
        return apps.AppsFor(mime).Select(a => new OpenWithChoice(a.Id, a.Name, a.Id == defaultId, a.Icon)).ToList();
    }

    public IResult OpenWithApp(IFileSystemEntry entry, OpenWithChoice app)
    {
        string mime = QueryMimeType(entry.PathToEntry);
        OpenWith(DesktopAppDatabase.LoadFromSystem(), app, entry.PathToEntry, mime, always: false);
        return SimpleResult.Ok();
    }

    private static void OpenWith(DesktopAppDatabase apps, OpenWithChoice choice, string path, string mime, bool always)
    {
        if (apps.Find(choice.Id) is not { } app)
            return;

        if (always)
            RunQuietly("xdg-mime", "default", app.Id, mime);

        IReadOnlyList<string> argv = DesktopExec.Expand(app, path);
        if (argv.Count == 0)
            return;

        try
        {
            ProcessStartInfo psi = new(argv[0])
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty,
            };
            foreach (string arg in argv.Skip(1))
                psi.ArgumentList.Add(arg);
            using Process? process = Process.Start(psi);
        }
        catch (Exception)
        {
            // The app couldn't be started (missing executable); nothing else to do here.
        }
    }

    private static string QueryMimeType(string path)
    {
        string? output = RunQuietly("xdg-mime", "query", "filetype", path);
        return string.IsNullOrWhiteSpace(output) ? "application/octet-stream" : output.Trim();
    }

    private static string? RunQuietly(string program, params string[] args)
    {
        try
        {
            ProcessStartInfo psi = new(program)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string arg in args)
                psi.ArgumentList.Add(arg);
            using Process? process = Process.Start(psi);
            if (process is null)
                return null;
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(5000);
            return process.ExitCode == 0 ? output : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
