using FileSurfer.Core.Models;

namespace FileSurfer.Core.Services.Shell;

/// <summary>
/// Drive Tools › Manage: Optimize, Cleanup and Format. Each hands the drive to the system's own
/// tool (Optimize Drives, Disk Cleanup and the Format dialog on Windows; the installed disk
/// utilities on Linux); Winnux never erases a drive itself.
/// </summary>
public interface IDriveTools
{
    public bool CanOptimize { get; }
    public bool CanCleanup { get; }
    public bool CanFormat { get; }

    /// <param name="drive">The drive's root folder (mount point, or "C:\").</param>
    /// <param name="owner">The window handle for modal system dialogs.</param>
    public IResult Optimize(string drive, nint owner);

    public IResult Cleanup(string drive, nint owner);

    public IResult Format(string drive, nint owner);
}
