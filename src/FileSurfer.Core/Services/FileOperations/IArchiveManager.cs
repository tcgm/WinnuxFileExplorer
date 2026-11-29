using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;

namespace FileSurfer.Core.Services.FileOperations;

/// <summary>
/// Defines archive-related operations used to detect archive files, create new archives from entries,
/// and extract archive contents to a destination path.
/// </summary>
public interface IArchiveManager
{
    /// <summary>
    /// Determines if the file is an archive.
    /// </summary>
    /// <param name="filePath">Path to the file</param>
    /// <returns><see langword="true"/> if the file has one of the supported extensions, otherwise <see langword="false"/>.</returns>
    bool IsArchived(string filePath);

    /// <summary>
    /// Compresses specified file paths into a new archive.
    /// </summary>
    /// <param name="entries">
    /// The files and directories to include in the archive.
    /// </param>
    /// <param name="destinationDir">
    /// The destination directory where the archive should be created.
    /// </param>
    /// <param name="archiveName">
    /// The base name to use for the created archive file.
    /// </param>
    /// <param name="reporter">
    /// Progress reporter used to publish archive creation progress.
    /// </param>
    /// <param name="ct">
    /// Cancellation token used to stop the archive operation.
    /// </param>
    /// <returns>
    /// A task that returns the operation result, including any error details if archive creation fails.
    /// </returns>
    Task<IResult> ArchiveEntriesAsync(
        IList<IFileSystemEntry> entries,
        string destinationDir,
        string archiveName,
        ProgressReporter reporter,
        CancellationToken ct
    );

    /// <summary>
    /// Extracts the archive, overwriting already existing files.
    /// </summary>
    /// <param name="archivePath">
    /// The full path to the archive file to extract.
    /// </param>
    /// <param name="destinationPath">
    /// The destination directory where archive contents should be extracted.
    /// </param>
    /// <param name="reporter">
    /// Progress reporter used to publish extraction progress.
    /// </param>
    /// <param name="ct">
    /// Cancellation token used to stop the extraction operation.
    /// </param>
    /// <returns>
    /// A task that returns the operation result, including any error details if extraction fails.
    /// </returns>
    Task<IResult> ExtractArchiveAsync(
        string archivePath,
        string destinationPath,
        ProgressReporter reporter,
        CancellationToken ct
    );

    /// <summary>
    /// Creates an archive of <paramref name="entries"/> in <paramref name="destinationDir"/> in
    /// the given format, named <paramref name="archiveName"/> plus the format's extension (with a
    /// number added if that name is taken).
    /// </summary>
    Task<IResult> ArchiveEntriesAsync(
        IList<IFileSystemEntry> entries,
        string destinationDir,
        string archiveName,
        ArchiveFormat format,
        ProgressReporter reporter,
        CancellationToken ct
    ) =>
        format == ArchiveFormat.Zip
            ? ArchiveEntriesAsync(entries, destinationDir, archiveName, reporter, ct)
            : Task.FromResult<IResult>(SimpleResult.Error("Creating this kind of archive isn't supported here."));

    /// <summary>
    /// Gets the folder name Extract all suggests: the archive's name without its archive
    /// extension ("photos" for "photos.tar.gz").
    /// </summary>
    string ExtractFolderName(string archivePath) => System.IO.Path.GetFileNameWithoutExtension(archivePath);

    /// <summary>
    /// Extracts the archive into <paramref name="extractTo"/>, which is created if missing. It
    /// may already exist (Explorer merges into it): files already there are never replaced, the
    /// conflicting entries are skipped and reported. On failure only a folder this call created
    /// is removed.
    /// </summary>
    Task<IResult> ExtractArchiveToAsync(
        string archivePath,
        string extractTo,
        ProgressReporter reporter,
        CancellationToken ct
    ) => Task.FromResult<IResult>(SimpleResult.Error("Extracting isn't supported here."));
}
