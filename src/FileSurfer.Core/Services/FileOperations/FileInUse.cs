using System;
using System.IO;

namespace FileSurfer.Core.Services.FileOperations;

/// <summary>
/// Explorer's "File In Use": tells whether a file couldn't be moved or deleted because another
/// program has it open (Windows' sharing and lock violations). Checked by trying to open the file
/// exclusively, so it doesn't depend on the (localized) error text.
/// </summary>
public static class FileInUse
{
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    /// <summary>
    /// Gets whether <paramref name="path"/> is a file another program holds open in a way that
    /// blocks moving or deleting it.
    /// </summary>
    public static bool IsLocked(string path)
    {
        if (!File.Exists(path))
            return false;
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException ex)
        {
            return IsLockError(ex);
        }
        catch (UnauthorizedAccessException)
        {
            return false; // a permission problem, not a lock
        }
    }

    /// <summary>
    /// Gets whether an exception is a sharing or lock violation.
    /// </summary>
    public static bool IsLockError(IOException ex) => ex.HResult is SharingViolation or LockViolation;
}
