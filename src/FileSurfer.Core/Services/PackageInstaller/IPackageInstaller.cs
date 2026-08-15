using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;

namespace FileSurfer.Core.Services.PackageInstaller;

/// <summary>
/// Provides OS-integrated installation of Linux archive packages (.tar, .tar.gz, .tar.bz2, etc.)
/// by extracting contents to an application directory and registering desktop shortcuts.
/// </summary>
public interface IPackageInstaller
{
    /// <summary>
    /// Determines whether the given archive path represents an installable package.
    /// </summary>
    bool IsInstallable(string archivePath);

    /// <summary>
    /// Installs the archive at <paramref name="archivePath"/> into the OS application directory,
    /// creating Start Menu and Desktop shortcuts as appropriate for the platform.
    /// </summary>
    Task<IResult> InstallAsync(
        string archivePath,
        ProgressReporter reporter,
        CancellationToken ct
    );
}
