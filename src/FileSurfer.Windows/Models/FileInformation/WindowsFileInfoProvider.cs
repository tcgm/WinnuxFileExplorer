using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileSurfer.Core;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;

namespace FileSurfer.Windows.Models.FileInformation;

/// <summary>
/// Provides Windows-specific local file-system information.
/// </summary>
public class WindowsFileInfoProvider : LocalFileInfoProvider
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> TypeNames =
        new(StringComparer.OrdinalIgnoreCase);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;

        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;

        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref ShFileInfo psfi, uint cbFileInfo, uint uFlags);

    private const uint FileAttributeNormal = 0x80;
    private const uint ShgfiTypeName = 0x400;
    private const uint ShgfiUseFileAttributes = 0x10;

    /// <summary>
    /// Explorer's type name ("Text Document", "PNG File") from the shell, by extension only (the
    /// file itself isn't touched), cached per extension.
    /// </summary>
    public override string? GetTypeName(string extension)
    {
        if (string.IsNullOrEmpty(extension))
            return null;

        return TypeNames.GetOrAdd(extension, ext =>
        {
            ShFileInfo info = new();
            IntPtr ok = SHGetFileInfo(
                "file" + ext,
                FileAttributeNormal,
                ref info,
                (uint)System.Runtime.InteropServices.Marshal.SizeOf<ShFileInfo>(),
                ShgfiTypeName | ShgfiUseFileAttributes
            );
            return ok != IntPtr.Zero && !string.IsNullOrWhiteSpace(info.szTypeName) ? info.szTypeName : null;
        });
    }

    public override DriveEntryInfo[] GetDrives() =>
        DriveInfo
            .GetDrives()
            .Where(static drive =>
            {
                try
                {
                    // For some drives retrieving these essential values throws an exception
                    // In that case they are skipped.
                    _ = $"{drive.Name}{drive.VolumeLabel}{drive.TotalSize}";
                    return drive.IsReady;
                }
                catch
                {
                    return false;
                }
            })
            .Select(driveInfo => new DriveEntryInfo(driveInfo))
            .ToArray();

    // Explorer's own list: the shortcuts in the Recent folder, newest first, pointing at files
    // that still exist.
    public override IEnumerable<string> GetRecentFiles()
    {
        string recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        if (!Directory.Exists(recent))
            yield break;

        IEnumerable<FileInfo> links;
        try
        {
            links = new DirectoryInfo(recent).GetFiles("*.lnk").OrderByDescending(f => f.LastWriteTimeUtc).Take(60).ToArray();
        }
        catch (Exception)
        {
            yield break;
        }

        dynamic? shell = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
        }
        catch (Exception) { }
        if (shell is null)
            yield break;

        foreach (FileInfo link in links)
        {
            string? target = null;
            try
            {
                target = (string)shell.CreateShortcut(link.FullName).TargetPath;
            }
            catch (Exception) { }
            if (!string.IsNullOrEmpty(target) && File.Exists(target))
                yield return target;
        }
    }

    public override IEnumerable<string> GetSpecialFolders()
    {
        (Environment.SpecialFolder, string)[] folders =
        [
            (Environment.SpecialFolder.Desktop, string.Empty),
            (Environment.SpecialFolder.UserProfile, "Downloads"),
            (Environment.SpecialFolder.MyDocuments, string.Empty),
            (Environment.SpecialFolder.ApplicationData, string.Empty),
            (Environment.SpecialFolder.MyPictures, string.Empty),
            (Environment.SpecialFolder.MyMusic, string.Empty),
            (Environment.SpecialFolder.MyVideos, string.Empty),
        ];
        foreach ((Environment.SpecialFolder folder, string suffix) in folders)
        {
            string folderPath;
            try
            {
                // Downloads has no SpecialFolder; it may also have been moved or renamed.
                folderPath = suffix == "Downloads"
                    ? KnownFolders.Downloads
                    : Path.Combine(Environment.GetFolderPath(folder), suffix);
            }
            catch
            {
                continue;
            }
            if (Directory.Exists(folderPath))
                yield return folderPath;
        }
    }

    public override bool IsHidden(string path, bool isDirectory)
    {
        if (FileSurferSettings.TreatDotFilesAsHidden)
        {
            int i = path.Length - 2;
            for (; i >= 0; i--)
                if (
                    path[i] == LocalPathTools.DirSeparator
                    || path[i] == LocalPathTools.OtherSeparator
                )
                    break;

            if (path.Length != 0 && path[i + 1] == '.')
                return true;
        }
        try
        {
            return isDirectory
                ? new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.Hidden)
                : new FileInfo(path).Attributes.HasFlag(FileAttributes.Hidden);
        }
        catch
        {
            return false;
        }
    }

    public override string GetRoot()
    {
        string dir = Directory.GetCurrentDirectory();
        return Path.GetPathRoot(dir)!;
    }

    public override bool IsLinkedToDirectory(string linkPath, out string directory)
    {
        directory = null!;
        if (!Path.GetExtension(linkPath).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            dynamic wshShell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic shortcut = wshShell.CreateShortcut(linkPath);

            string targetPath = (string)shortcut.TargetPath;
            if (Directory.Exists(targetPath))
            {
                directory = targetPath;
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }
}
