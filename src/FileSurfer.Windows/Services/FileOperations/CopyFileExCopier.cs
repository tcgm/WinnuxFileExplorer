using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using FileSurfer.Core.Services.Dialogs;

namespace FileSurfer.Windows.Services.FileOperations;

/// <summary>
/// Copies a file with <c>CopyFileEx</c>, the API Explorer uses: it keeps attributes, timestamps
/// and alternate data streams (including the Mark of the Web), reports bytes through its progress
/// callback, and deletes the partial destination when cancelled.
/// </summary>
public static class CopyFileExCopier
{
    private const uint CopyFileFailIfExists = 0x00000001;
    private const uint ProgressContinue = 0;
    private const uint ProgressCancel = 1;
    private const int ErrorRequestAborted = 1235;

    private delegate uint CopyProgressRoutine(
        long totalFileSize,
        long totalBytesTransferred,
        long streamSize,
        long streamBytesTransferred,
        uint streamNumber,
        uint callbackReason,
        IntPtr sourceFile,
        IntPtr destinationFile,
        IntPtr data
    );

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CopyFileEx(
        string existingFileName,
        string newFileName,
        CopyProgressRoutine progressRoutine,
        IntPtr data,
        IntPtr cancel,
        uint copyFlags
    );

    /// <summary>
    /// Adds the <c>\\?\</c> prefix to a full path of 248 characters or more, so Win32 calls
    /// accept it beyond MAX_PATH even where long paths aren't enabled system-wide.
    /// </summary>
    public static string LongPath(string path)
    {
        if (path.Length < 248 || path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;
        string full = System.IO.Path.GetFullPath(path);
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    /// <summary>
    /// A <see cref="Core.Services.FileOperations.FileCopier"/> backed by CopyFileEx.
    /// </summary>
    public static void Copy(string source, string destination, ProgressReporter reporter, CancellationToken ct)
    {
        long reported = 0;
        bool cancelled = false;
        CopyProgressRoutine progress = (_, transferred, _, _, _, _, _, _, _) =>
        {
            reporter.AddBytes(transferred - reported);
            reported = transferred;
            try
            {
                // The callback runs on the copying thread, so blocking here pauses the copy.
                reporter.WaitIfPaused(ct);
            }
            catch (OperationCanceledException) { }
            if (!ct.IsCancellationRequested)
                return ProgressContinue;

            cancelled = true;
            return ProgressCancel;
        };

        bool ok = CopyFileEx(LongPath(source), LongPath(destination), progress, IntPtr.Zero, IntPtr.Zero, CopyFileFailIfExists);
        GC.KeepAlive(progress);
        if (ok)
            return;

        int error = Marshal.GetLastWin32Error();
        if (cancelled || error == ErrorRequestAborted)
            throw new OperationCanceledException(ct);
        throw new IOException(new Win32Exception(error).Message, unchecked((int)0x80070000 | error));
    }
}
