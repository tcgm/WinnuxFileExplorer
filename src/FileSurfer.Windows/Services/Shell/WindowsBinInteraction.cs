using System.Collections.Generic;
using System.IO;
using System;
using System.Runtime.InteropServices;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;
using Microsoft.VisualBasic.FileIO;

namespace FileSurfer.Windows.Services.Shell;

/// <summary>
/// Interacts with the Windows <see cref="Shell"/> and <see cref="System.Runtime.InteropServices"/>
/// in order to restore files and directories from the system trash.
/// </summary>
public class WindowsBinInteraction : IBinInteraction
{
    private const int BinFolderId = 10;
    private const string DeletedFromProperty = "System.Recycle.DeletedFrom";
    private const string DateDeletedProperty = "System.Recycle.DateDeleted";

    // Canonical (language-independent) name of the Recycle Bin's "Restore" verb. Matching the
    // displayed caption only worked on English Windows.
    private const string RestoreVerb = "undelete";

    private readonly StaWorkerSync _workerSync = new("Bin worker thread");

    public IResult RestoreFile(string originalFilePath) => RestoreAny(originalFilePath);

    public IResult RestoreDir(string originalDirPath) => RestoreAny(originalDirPath);

    // The shell's Restore verb, or (for paths it can't handle, e.g. longer than MAX_PATH) the
    // newest matching item put back straight from the Recycle Bin's folder.
    private IResult RestoreAny(string originalPath)
    {
        IResult shell = originalPath.Length < MaxPath
            ? _workerSync.Invoke(() => RestoreInternal(originalPath))
            : SimpleResult.Error($"Entry: \"{originalPath}\" not found.");
        if (shell.IsOk)
            return shell;
        foreach (TrashedItem item in ListTrash()) // newest first
            if (string.Equals(item.OriginalPath, Path.GetFullPath(originalPath), StringComparison.OrdinalIgnoreCase))
                return RecycleBinFiles.Restore(item);
        return shell;
    }

    // The shell's file operations stop at MAX_PATH; longer paths go straight into the bin.
    private const int MaxPath = 260;

    private static string? BinDirFor(string path)
    {
        string? sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
        string? root = Path.GetPathRoot(Path.GetFullPath(path));
        return sid is null || string.IsNullOrEmpty(root) ? null : Path.Combine(root, "$Recycle.Bin", sid);
    }

    private static SimpleResult RestoreInternal(string originalPath)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        dynamic bin = shell.NameSpace(BinFolderId);
        SimpleResult result = SimpleResult.Error($"Entry: \"{originalPath}\" not found.");
        try
        {
            // Several deleted items can share an original path; restore the most recently deleted
            // one, which is the one an undo refers to.
            dynamic? newest = null;
            DateTime newestDeleted = DateTime.MinValue;
            foreach (dynamic item in bin.Items())
            {
                if (
                    !TryGetOriginalPath(item, out string? itemOriginalPath)
                    || !LocalPathTools.PathsAreEqual(itemOriginalPath, originalPath)
                )
                    continue;

                DateTime deleted = GetDateDeleted(item);
                if (newest is null || deleted > newestDeleted)
                {
                    newest = item;
                    newestDeleted = deleted;
                }
            }

            if (newest is not null)
            {
                newest.InvokeVerb(RestoreVerb);
                result = SimpleResult.Ok();
            }
        }
        catch (Exception ex)
        {
            result = SimpleResult.Error(ex.Message);
        }
        Marshal.FinalReleaseComObject(bin);
        Marshal.FinalReleaseComObject(shell);

        return result;
    }

    private static bool TryGetOriginalPath(dynamic item, out string? originalPath)
    {
        originalPath = null;
        try
        {
            string? deletedFrom = item.ExtendedProperty(DeletedFromProperty) as string;
            string? itemName = item.Name as string;
            if (string.IsNullOrWhiteSpace(deletedFrom) || string.IsNullOrWhiteSpace(itemName))
                return false;

            originalPath = LocalPathTools.NormalizePath(
                LocalPathTools.Combine(deletedFrom, itemName)
            );
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static DateTime GetDateDeleted(dynamic item)
    {
        try
        {
            return item.ExtendedProperty(DateDeletedProperty) is DateTime deleted
                ? deleted
                : DateTime.MinValue;
        }
        catch
        {
            return DateTime.MinValue;
        }
    }

    public bool SupportsTrashView => true;

    public IReadOnlyList<TrashedItem> ListTrash() => RecycleBinFiles.List(UserBinDirs());

    public IResult RestoreItem(TrashedItem item) => RecycleBinFiles.Restore(item);

    public IResult PurgeItem(TrashedItem item) => RecycleBinFiles.Purge(item);

    // <drive>\$Recycle.Bin\<current user's SID> on every ready fixed or removable drive.
    private static IEnumerable<string> UserBinDirs()
    {
        string? sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
        if (sid is null)
            yield break;

        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            bool usable;
            try
            {
                usable = drive.IsReady && drive.DriveType is DriveType.Fixed or DriveType.Removable;
            }
            catch (IOException)
            {
                usable = false;
            }
            if (!usable)
                continue;

            string binDir = Path.Combine(drive.RootDirectory.FullName, "$Recycle.Bin", sid);
            if (Directory.Exists(binDir))
                yield return binDir;
        }
    }

    public IResult MoveFileToTrash(string filePath)
    {
        if (filePath.Length >= MaxPath && BinDirFor(filePath) is { } binDir)
            return RecycleBinFiles.SendToBin(filePath, isDirectory: false, binDir);
        try
        {
            FileSystem.DeleteFile(
                filePath,
                UIOption.OnlyErrorDialogs,
                RecycleOption.SendToRecycleBin,
                UICancelOption.ThrowException
            );
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    public IResult MoveDirToTrash(string dirPath)
    {
        if (dirPath.Length >= MaxPath && BinDirFor(dirPath) is { } binDir)
            return RecycleBinFiles.SendToBin(dirPath, isDirectory: true, binDir);
        try
        {
            FileSystem.DeleteDirectory(
                dirPath,
                UIOption.OnlyErrorDialogs,
                RecycleOption.SendToRecycleBin,
                UICancelOption.ThrowException
            );
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    public void Dispose() => _workerSync.Dispose();
}
