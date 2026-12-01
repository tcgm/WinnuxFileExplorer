using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations.Undoable;
using FileSurfer.Core.ViewModels;
using Mono.Unix;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// What the Linux property sheet shows about an entry, besides the entry itself.
/// </summary>
/// <param name="Info">.NET info for the entry (dates).</param>
/// <param name="Permissions">Unix permissions in <c>rwxrwxrwx</c> form.</param>
/// <param name="Owner">"user" or "user:group".</param>
/// <param name="CanChangePermissions">Whether the current user owns the entry (or is root).</param>
/// <param name="OpensWith">Name of the default app for a file, if known.</param>
public sealed record LinuxEntryDetails(
    FileSystemInfo Info,
    string Permissions,
    string Owner,
    bool CanChangePermissions,
    string? OpensWith,
    string? Tab = null,
    Action<IUndoableFileOperation>? RecordUndo = null,
    string? Group = null,
    IReadOnlyList<string>? Groups = null
);

/// <summary>
/// Factory to create properties window view-model
/// </summary>
public interface IPropertiesVmFactory
{
    /// <summary>
    /// Creates the Properties window view-model.
    /// </summary>
    public IDisplayable GetPropertiesVm(FileSystemEntryViewModel entry, LinuxEntryDetails details);
}

/// <summary>
/// Linux implementation of <see cref="IPropertiesVmFactory"/>.
/// </summary>
public sealed class LinuxPropertiesVmFactory : IPropertiesVmFactory
{
    public IDisplayable GetPropertiesVm(FileSystemEntryViewModel entry, LinuxEntryDetails details)
    {
        string path = entry.PathToEntry;
        DriveSpace? drive = entry.IsDirectory ? DriveAt(path) : null;
        return new PropertiesWindowViewModel(entry, details.Permissions)
        {
            Drive = drive,
            ReadDetails = entry.IsDirectory ? null : ct => MediaDetails.Read(path, ct),
            Size = entry.IsDirectory ? "Calculating..." : PropertiesWindowViewModel.FormatSize(entry.SizeB ?? 0),
            // A drive's size comes from the file system, not from adding up every file.
            Measure = drive is null ? ct => MeasureTree(path, ct) : null,
            DateCreated = details.Info.CreationTime,
            DateAccessed = details.Info.LastAccessTime,
            DateModified = details.Info.LastWriteTime,
            Owner = details.Owner,
            OpensWith = details.OpensWith,
            // Renaming updates `path`, which the other callbacks share.
            Rename = newName =>
            {
                string oldPath = path;
                IResult result = RenameEntry(path, newName, entry.IsDirectory);
                if (result.IsOk)
                {
                    path = Path.Combine(Path.GetDirectoryName(path) ?? "/", newName);
                    details.RecordUndo?.Invoke(new RenamedFromProperties(oldPath, path, entry.IsDirectory));
                }
                return result;
            },
            ChangeOpensWith = entry.IsDirectory
                ? null
                : (vm, owner) => LinuxFileProperties.ShowChangeDefaultDialog(path, owner, name => vm.OpensWith = name),
            InitialTab = details.Tab,
            ApplyPermissions = details.CanChangePermissions ? perms => SetPermissions(path, perms) : null,
            ApplyPermissionsToContents = details.CanChangePermissions && entry.IsDirectory
                ? perms =>
                {
                    (IResult result, IReadOnlyList<(string Path, int Mode)> before) = SetPermissionsRecursive(path, perms);
                    if (before.Count > 0)
                        details.RecordUndo?.Invoke(new PermissionsChanged(before));
                    return result;
                }
                : null,
            SavedGroup = details.Group,
            Groups = details.Groups,
            ApplyGroup = details.CanChangePermissions && details.Groups is { Count: > 0 } ? group => SetGroup(path, group) : null,
            ReadOnlyReason = details.CanChangePermissions
                ? null
                : "Only the owner of this item (or an administrator) can change its permissions.",
        };
    }

    /// <summary>
    /// A rename made from the Properties name box, for the window's undo history: undo renames
    /// it back, redo renames it again (with the same checks, so nothing is overwritten).
    /// </summary>
    private sealed class RenamedFromProperties(string oldPath, string newPath, bool isDirectory) : IUndoableFileOperation
    {
        public Task<IResult> InvokeAsync(ProgressReporter reporter, CancellationToken ct) =>
            Task.FromResult(RenameEntry(oldPath, Path.GetFileName(newPath), isDirectory));

        public Task<IResult> UndoAsync(ProgressReporter reporter, CancellationToken ct) =>
            Task.FromResult(RenameEntry(newPath, Path.GetFileName(oldPath), isDirectory));
    }

    /// <summary>
    /// The Properties name box's rename: the same rules as renaming in the file list (no path
    /// separators, not "." or "..", nothing already there), without overwriting anything.
    /// </summary>
    public static IResult RenameEntry(string path, string newName, bool isDirectory)
    {
        if (!LocalPathTools.IsValidEntryName(newName))
            return SimpleResult.Error($"\"{newName}\" isn't a valid name.");
        string dir = Path.GetDirectoryName(path) ?? "/";
        string target = Path.Combine(dir, newName);
        if (target == path)
            return SimpleResult.Ok();
        bool caseOnly = string.Equals(target, path, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (File.Exists(target) || Directory.Exists(target)))
            return SimpleResult.Error($"There is already an item named \"{newName}\" in this location.");
        try
        {
            if (isDirectory)
                Directory.Move(path, target);
            else
                File.Move(path, target);
            return SimpleResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    /// <summary>
    /// The drive whose mount point is <paramref name="path"/>; null for any other folder.
    /// </summary>
    public static DriveSpace? DriveAt(string path)
    {
        string target = path.Length > 1 ? path.TrimEnd('/') : path;
        try
        {
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                string root = d.RootDirectory.FullName;
                if ((root.Length > 1 ? root.TrimEnd('/') : root) != target || !d.IsReady)
                    continue;
                return new DriveSpace(DriveTypeName(d.DriveType), d.DriveFormat, d.TotalSize, d.AvailableFreeSpace);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// <summary>
    /// Explorer's name for a drive type.
    /// </summary>
    public static string DriveTypeName(DriveType type) =>
        type switch
        {
            DriveType.Removable => "Removable Disk",
            DriveType.Network => "Network location",
            DriveType.CDRom => "CD Drive",
            DriveType.Ram => "RAM Disk",
            _ => "Local Disk",
        };

    /// <summary>
    /// Applies <paramref name="permissions"/> to the folder <paramref name="path"/> and to
    /// everything in it, with smart X for files (see <see cref="UnixPermissions.ApplyToContent"/>).
    /// Symbolic links are neither changed nor followed. Returns the previous modes of what was
    /// changed, for undo.
    /// </summary>
    public static (IResult Result, IReadOnlyList<(string Path, int Mode)> Before) SetPermissionsRecursive(string path, UnixPermissions permissions)
    {
        List<(string, int)> before = [];
        Result result = Result.Ok();
        void Change(string item, bool isDir, bool top)
        {
            try
            {
                int mode = (int)File.GetUnixFileMode(item);
                int next = top ? permissions.ApplyTo(mode) : permissions.ApplyToContent(mode, isDir);
                if (next != mode)
                {
                    File.SetUnixFileMode(item, (UnixFileMode)next);
                    before.Add((item, mode));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.AddError($"\"{item}\": {ex.Message}");
            }
        }

        // The folder first, so that it can be entered if the new permissions allow it; then
        // its contents, top down.
        Change(path, isDir: true, top: true);
        Stack<string> pending = new([path]);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            IEnumerable<FileSystemInfo> children;
            try
            {
                children = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.AddError($"\"{dir}\": {ex.Message}");
                continue;
            }
            foreach (FileSystemInfo child in children)
            {
                if (child.LinkTarget is not null)
                    continue; // never change or follow links
                bool isDir = child is DirectoryInfo;
                Change(child.FullName, isDir, top: false);
                if (isDir)
                    pending.Push(child.FullName);
            }
        }
        return (result, before);
    }

    /// <summary>
    /// Permissions applied to a folder's contents, for the window's undo history: undo puts
    /// every changed item's previous mode back; redo sets the new ones again.
    /// </summary>
    private sealed class PermissionsChanged(IReadOnlyList<(string Path, int Mode)> before) : IUndoableFileOperation
    {
        private readonly List<(string Path, int Mode)> _after = [];

        public Task<IResult> InvokeAsync(ProgressReporter reporter, CancellationToken ct) =>
            Task.FromResult(Restore(_after));

        public Task<IResult> UndoAsync(ProgressReporter reporter, CancellationToken ct)
        {
            _after.Clear();
            foreach ((string path, int _) in before)
            {
                try
                {
                    _after.Add((path, (int)File.GetUnixFileMode(path)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            // Parents were changed before their contents; restore contents first.
            return Task.FromResult(Restore(before.Reverse()));
        }

        private static IResult Restore(IEnumerable<(string Path, int Mode)> modes)
        {
            Result result = Result.Ok();
            foreach ((string path, int mode) in modes)
            {
                try
                {
                    File.SetUnixFileMode(path, (UnixFileMode)mode);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result.AddError($"\"{path}\": {ex.Message}");
                }
            }
            return result;
        }
    }

    /// <summary>
    /// Gives <paramref name="path"/> the group <paramref name="groupName"/>, keeping its owner
    /// (chgrp; allowed for the owner when they belong to the group, and for root).
    /// </summary>
    public static IResult SetGroup(string path, string groupName)
    {
        try
        {
            uint gid = (uint)new UnixGroupInfo(groupName).GroupId;
            if (Mono.Unix.Native.Syscall.chown(path, unchecked((uint)-1), gid) != 0)
                return SimpleResult.Error(
                    $"The group of \"{Path.GetFileName(path)}\" couldn't be changed: {Mono.Unix.Native.Stdlib.strerror(Mono.Unix.Native.Stdlib.GetLastError())}"
                );
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    /// <summary>
    /// The groups the current user belongs to (primary and supplementary), by name.
    /// </summary>
    public static IReadOnlyList<string> UserGroups()
    {
        try
        {
            uint[] gids = new uint[256];
            int count = Mono.Unix.Native.Syscall.getgroups(gids);
            HashSet<uint> all = count > 0 ? [.. gids.Take(count)] : [];
            all.Add(Mono.Unix.Native.Syscall.getegid());
            List<string> names = [];
            foreach (uint gid in all)
            {
                try
                {
                    names.Add(new UnixGroupInfo(gid).GroupName);
                }
                catch (ArgumentException)
                {
                    // A group id without a name; it can't be chosen by name.
                }
            }
            return names.OrderBy(n => n, StringComparer.Ordinal).ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// Replaces the rwx bits of <paramref name="path"/>, keeping setuid, setgid and sticky.
    /// </summary>
    public static IResult SetPermissions(string path, UnixPermissions permissions)
    {
        try
        {
            int mode = (int)File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, (UnixFileMode)permissions.ApplyTo(mode));
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    /// <summary>
    /// Measures a file or a folder tree: total size, allocated size, files and folders. Symbolic
    /// links are counted as entries but not followed. Unreadable folders are skipped.
    /// </summary>
    public static SizeMeasurement MeasureTree(string path, CancellationToken ct)
    {
        long bytes = 0;
        long onDisk = 0;
        int files = 0;
        int folders = 0;

        Stack<string> pending = new();
        if (Directory.Exists(path) && new DirectoryInfo(path).LinkTarget is null)
            pending.Push(path);
        else
            AddFile(path);

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string dir = pending.Pop();
            IEnumerable<FileSystemInfo> children;
            try
            {
                children = new DirectoryInfo(dir).EnumerateFileSystemInfos();
                foreach (FileSystemInfo child in children)
                {
                    if (child is DirectoryInfo && child.LinkTarget is null)
                    {
                        folders++;
                        pending.Push(child.FullName);
                    }
                    else
                        AddFile(child.FullName);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip what can't be read, as Explorer does.
            }
        }
        return new SizeMeasurement(bytes, onDisk, files, folders);

        void AddFile(string file)
        {
            files++;
            try
            {
                // lstat: a link counts as itself, not as its target.
                UnixFileSystemInfo info = UnixFileSystemInfo.GetFileSystemEntry(file);
                bytes += info.Length;
                onDisk += info.BlocksAllocated * 512;
            }
            catch (Exception)
            {
                // Vanished or unreadable.
            }
        }
    }
}
