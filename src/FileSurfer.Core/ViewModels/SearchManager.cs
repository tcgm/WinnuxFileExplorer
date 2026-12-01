using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using FileSurfer.Core.Extensions;
using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Core.ViewModels;

/// <summary>
/// Coordinates cancellable recursive searches across a file system and pushes matching entries to
/// the UI in buffered batches while maintaining a simple animated search status label.
/// </summary>
public class SearchManager : IDisposable
{
    private const int ChunkSize = 50;
    private const int SearchAnimationPeriodMs = 500;
    private const string SearchingFinishedLabel = "Searching finished";
    private static readonly IReadOnlyList<string> SearchingStates =
    [
        "Searching",
        "Searching.",
        "Searching..",
        "Searching...",
    ];

    private readonly Action<string> _updateAnimation;
    private readonly Action<FileSystemEntryViewModel> _putEntry;
    private readonly DispatcherTimer _animationTimer;
    private readonly SemaphoreSlim _searchLock = new(1, 1);

    private CancellationTokenSource _searchCts = new();
    private Task<int?>? _activeSearchTask = null;

    /// <summary>
    /// Creates a new <see cref="SearchManager"/> instance.
    /// </summary>
    /// <param name="updateAnimation">
    /// Callback invoked whenever the search status label should be updated (for example
    /// <c>Searching...</c> and <c>Searching finished</c>).
    /// </param>
    /// <param name="putEntry">
    /// Callback invoked for each matching <see cref="FileSystemEntryViewModel"/> discovered during
    /// search result streaming.
    /// </param>
    public SearchManager(Action<string> updateAnimation, Action<FileSystemEntryViewModel> putEntry)
    {
        _updateAnimation = updateAnimation;
        _putEntry = putEntry;
        _animationTimer = GetAnimationTimer();
    }

    private async Task WaitForActiveAsync()
    {
        if (!_searchCts.IsCancellationRequested)
            await _searchCts.CancelAsync();

        if (_activeSearchTask is not null)
        {
            try
            {
                await _activeSearchTask;
            }
            catch (OperationCanceledException)
            {
                // Expected
            }
        }
    }

    /// <summary>
    /// Requests cancellation for the currently running search, if any, and waits until the active
    /// search task has fully completed.
    /// </summary>
    /// <returns>
    /// A task that completes once cancellation has been requested and the active search has
    /// stopped processing.
    /// </returns>
    public async Task CancelSearchAsync()
    {
        await _searchLock.WaitAsync();
        try
        {
            await WaitForActiveAsync();
        }
        finally
        {
            _searchLock.Release();
        }
    }

    private DispatcherTimer GetAnimationTimer()
    {
        int index = 0;
        DispatcherTimer timer = new()
        {
            Interval = TimeSpan.FromMilliseconds(SearchAnimationPeriodMs),
        };

        timer.Tick += (_, _) =>
        {
            if (!_searchCts.IsCancellationRequested)
                _updateAnimation(SearchingStates[index = (index + 1) % SearchingStates.Count]);
        };
        return timer;
    }

    private CancellationToken ResetToken()
    {
        _searchCts.Dispose();
        _searchCts = new CancellationTokenSource();
        return _searchCts.Token;
    }

    /// <summary>
    /// Starts a new recursive search from the given directory. If another search is already
    /// running, it is canceled and awaited before the new one begins.
    /// </summary>
    /// <param name="fileSystem">
    /// File system abstraction used to enumerate directories and files.
    /// </param>
    /// <param name="searchQuery">
    /// Case-insensitive query string matched against entry names.
    /// </param>
    /// <param name="dirToSearch">
    /// Absolute path of the root directory where traversal starts.
    /// </param>
    /// <returns>
    /// A task that resolves to the number of entries found, or <see langword="null"/> if the
    /// search was canceled before completion.
    /// </returns>
    public Task<int?> SearchAsync(IFileSystem fileSystem, string searchQuery, string dirToSearch) =>
        SearchAsync(fileSystem, searchQuery, [dirToSearch], recursive: true);

    /// <summary>
    /// Searches <paramref name="roots"/> in turn (the Search tab's Location: the current folder,
    /// or This PC's folders and drives); without <paramref name="recursive"/> only the roots'
    /// own entries are matched ("All subfolders" off).
    /// </summary>
    public async Task<int?> SearchAsync(
        IFileSystem fileSystem,
        string searchQuery,
        IReadOnlyList<string> roots,
        bool recursive,
        bool searchContents = false
    )
    {
        _searchContents = searchContents;
        _contentsReadable = fileSystem.IsLocal(); // contents are read from local files only
        await _searchLock.WaitAsync();
        try
        {
            if (_activeSearchTask is not null)
                await WaitForActiveAsync();

            CancellationToken token = ResetToken();
            _updateAnimation(SearchingStates[0]);
            _animationTimer.Start();
            _activeSearchTask = SearchRootsAsync(fileSystem, searchQuery, roots, recursive, token);
        }
        finally
        {
            _searchLock.Release();
        }

        int? foundEntries;
        try
        {
            foundEntries = await _activeSearchTask;
        }
        catch (OperationCanceledException)
        {
            foundEntries = null;
        }
        finally
        {
            await _searchLock.WaitAsync();
            try
            {
                _animationTimer.Stop();
                if (!_searchCts.IsCancellationRequested)
                    _updateAnimation(SearchingFinishedLabel);

                _activeSearchTask = null;
            }
            finally
            {
                _searchLock.Release();
            }
        }

        return foundEntries;
    }

    /// <summary>
    /// Safety net against symlink cycles that can't be detected cheaply (e.g. on SFTP).
    /// </summary>
    private const int MaxSearchDepth = 64;

    // Symlinked directories are listed as results but not descended into, so a link pointing at
    // an ancestor can't make the search loop forever.
    private static bool IsSymlinkedDir(string path)
    {
        try
        {
            return new DirectoryInfo(path).LinkTarget is not null;
        }
        catch (Exception)
        {
            return true; // unreadable: don't descend
        }
    }

    private async Task<int?> SearchRootsAsync(
        IFileSystem fileSystem,
        string searchQuery,
        IReadOnlyList<string> roots,
        bool recursive,
        CancellationToken ct
    )
    {
        int found = 0;
        _shown.Clear();
        SearchQuery parsed = SearchQuery.Parse(searchQuery);
        foreach (string root in roots)
        {
            // Results from the system's index first (at once), then the crawl adds the rest.
            if (fileSystem is LocalFileSystem { SearchIndex: { } index } && parsed.Words.Count > 0 && parsed.Content is null && !_searchContents)
                found += await SearchIndexAsync(fileSystem, index, parsed, searchQuery, root, recursive, ct);
            if (ct.IsCancellationRequested)
                return null;
            if (await SearchDirectoryAsync(fileSystem, searchQuery, root, recursive ? MaxSearchDepth : 0, ct) is not { } count)
                return null;
            found += count;
        }
        return found;
    }

    // Paths already listed (from the index), so the crawl doesn't list them twice.
    private readonly HashSet<string> _shown = new(StringComparer.Ordinal);

    private async Task<int> SearchIndexAsync(
        IFileSystem fileSystem,
        ISearchIndex index,
        SearchQuery parsed,
        string searchQuery,
        string root,
        bool recursive,
        CancellationToken ct
    )
    {
        IReadOnlyList<string>? paths;
        try
        {
            paths = await index.FindAsync(parsed.Words, root, recursive, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return 0; // the crawl still finds everything
        }
        if (paths is null || ct.IsCancellationRequested)
            return 0;

        List<FileSystemEntryViewModel> results = await Task.Run(
            () =>
            {
                List<FileEntryInfo> files = [];
                List<DirectoryEntryInfo> dirs = [];
                Dictionary<string, bool> hiddenDirs = new(StringComparer.Ordinal);
                foreach (string path in paths)
                {
                    if (ct.IsCancellationRequested)
                        break;
                    try
                    {
                        if (Directory.Exists(path))
                        {
                            DirectoryInfo dir = new(path);
                            if (Visible(fileSystem, root, path, true, hiddenDirs))
                                dirs.Add(new DirectoryEntryInfo(dir));
                        }
                        else if (File.Exists(path) && Visible(fileSystem, root, path, false, hiddenDirs))
                            files.Add(new FileEntryInfo(new FileInfo(path)));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        // gone or unreadable since it was indexed
                    }
                }
                List<FileSystemEntryViewModel> found = [.. GetFiles(fileSystem, files, searchQuery), .. GetDirs(fileSystem, dirs, searchQuery)];
                return found;
            },
            ct
        );
        foreach (FileSystemEntryViewModel result in results)
            _shown.Add(result.PathToEntry);
        await PushResultsAsync(results, ct);
        return results.Count;
    }

    // An indexed entry is listed only if the crawl would reach it: hidden items (and anything
    // inside hidden folders) only when hidden items are shown.
    private static bool Visible(IFileSystem fileSystem, string root, string path, bool isDir, Dictionary<string, bool> hiddenDirs)
    {
        if (FileSurferSettings.ShowHiddenFiles)
            return true;
        IFileInfoProvider info = fileSystem.FileInfoProvider;
        if (info.IsHidden(path, isDir))
            return false;
        string rootFull = Path.TrimEndingDirectorySeparator(root);
        for (string? dir = Path.GetDirectoryName(path); dir is not null && dir.Length > rootFull.Length; dir = Path.GetDirectoryName(dir))
        {
            if (!hiddenDirs.TryGetValue(dir, out bool hidden))
                hiddenDirs[dir] = hidden = info.IsHidden(dir, true);
            if (hidden)
                return false;
        }
        return true;
    }

    private async Task<int?> SearchDirectoryAsync(
        IFileSystem fileSystem,
        string searchQuery,
        string dirToSearch,
        int maxDepth,
        CancellationToken ct
    )
    {
        Queue<(string Path, int Depth)> directories = new();
        directories.Enqueue((dirToSearch, 0));
        bool isLocal = fileSystem.IsLocal();

        int foundEntries = 0;
        while (directories.Count > 0 && !ct.IsCancellationRequested)
        {
            (string currentDirPath, int depth) = directories.Dequeue();

            DirectoryContents entries = await GetAllEntriesAsync(fileSystem, currentDirPath, ct);
            Task<List<FileSystemEntryViewModel>> filesTask = Task.Run(
                () => GetFiles(fileSystem, entries.Files, searchQuery),
                ct
            );
            Task<List<FileSystemEntryViewModel>> dirsTask = Task.Run(
                () => GetDirs(fileSystem, entries.Dirs, searchQuery),
                ct
            );
            await Task.WhenAll(filesTask, dirsTask);

            foundEntries += filesTask.Result.Count + dirsTask.Result.Count;
            await PushResultsAsync(filesTask.Result.Concat(dirsTask.Result), ct);

            if (depth >= maxDepth)
                continue;

            foreach (DirectoryEntryInfo dir in entries.Dirs)
                if (!isLocal || !IsSymlinkedDir(dir.PathToEntry))
                    directories.Enqueue((dir.PathToEntry, depth + 1));
        }
        return ct.IsCancellationRequested ? null : foundEntries;
    }

    private async Task PushResultsAsync(
        IEnumerable<FileSystemEntryViewModel> results,
        CancellationToken token
    )
    {
        FileSystemEntryViewModel[] buffer = new FileSystemEntryViewModel[ChunkSize];
        foreach (int added in results.EfficientChunk(buffer))
        {
            if (token.IsCancellationRequested)
                return;

            try
            {
                await Dispatcher.UIThread.InvokeAsync(
                    () =>
                    {
                        for (int i = 0; i < added; i++)
                            if (!token.IsCancellationRequested)
                                _putEntry(buffer[i]);
                    },
                    DispatcherPriority.Background,
                    token
                );
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private static async Task<DirectoryContents> GetAllEntriesAsync(
        IFileSystem fileSystem,
        string directory,
        CancellationToken ct
    )
    {
        ValueResult<DirectoryContents> result =
            await fileSystem.FileInfoProvider.GetPathEntriesAsync(
                directory,
                FileSurferSettings.ShowHiddenFiles,
                FileSurferSettings.ShowProtectedFiles,
                ct
            );

        return result.IsOk ? result.Value : new DirectoryContents { Files = [], Dirs = [] };
    }

    private List<FileSystemEntryViewModel> GetFiles(
        IFileSystem fileSystem,
        IReadOnlyList<FileEntryInfo> files,
        string query
    ) =>
        FilterPaths(files.Where(f => !_shown.Contains(f.PathToEntry)), query)
            .Select(fileInfo => new FileSystemEntryViewModel(fileSystem, fileInfo))
            .ToList();

    private List<FileSystemEntryViewModel> GetDirs(
        IFileSystem fileSystem,
        IReadOnlyList<DirectoryEntryInfo> dirs,
        string query
    ) =>
        FilterPaths(dirs.Where(d => !_shown.Contains(d.PathToEntry)), query)
            .Select(entry => new FileSystemEntryViewModel(fileSystem, entry))
            .ToList();

    // Name words plus Explorer's Refine filters (datemodified:, kind:, size:, type:), and for
    // local files content: and Advanced options › File contents (words found in the file).
    private IEnumerable<T> FilterPaths<T>(IEnumerable<T> entries, string query)
        where T : IFileSystemEntry
    {
        SearchQuery parsed = SearchQuery.Parse(query);
        DateTime now = DateTime.Now;
        bool contents = _searchContents && _contentsReadable;
        return entries.Where(entry =>
        {
            if (entry is FileEntryInfo file)
            {
                if (!parsed.FiltersMatch(file.Name, false, file.LastModified, file.SizeB, now))
                    return false;
                if (parsed.Content is { } needle && (!_contentsReadable || !SearchQuery.FileContains(file.PathToEntry, [needle])))
                    return false;
                return parsed.NameMatches(file.Name) || (contents && parsed.Words.Count > 0 && SearchQuery.FileContains(file.PathToEntry, parsed.Words));
            }
            // A content: filter only ever matches files.
            if (parsed.Content is not null)
                return false;
            return entry is DirectoryEntryInfo dir
                ? parsed.Matches(dir.Name, true, dir.LastModified, null, now)
                : parsed.Matches(entry.Name, entry is DirectoryEntry, DateTime.MinValue, null, now);
        });
    }

    private bool _searchContents;
    private bool _contentsReadable;

    public void Dispose()
    {
        _searchLock.Dispose();
        _searchCts.Cancel();
        _searchCts.Dispose();
        _animationTimer.Stop();
    }
}
