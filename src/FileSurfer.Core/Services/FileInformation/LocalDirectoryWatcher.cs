using System;
using System.IO;
using System.Threading;

namespace FileSurfer.Core.Services.FileInformation;

/// <summary>
/// Watches one local directory (non-recursively) for changes using the OS change notification
/// API (inotify on Linux, ReadDirectoryChangesW on Windows) and reports them, debounced, through
/// <see cref="Changed"/>.
/// </summary>
/// <remarks>
/// Replaces polling the directory's modification time, which misses edits to files inside the
/// directory (their size and date columns went stale). If the watcher can't be created or
/// reports an error (e.g. the inotify watch limit is reached, or a network mount doesn't deliver
/// events), <see cref="IsWatching"/> becomes <see langword="false"/> so callers can fall back to
/// polling.
/// </remarks>
public sealed class LocalDirectoryWatcher : IDisposable
{
    private readonly TimeSpan _debounce;
    private readonly Timer _debounceTimer;
    private readonly object _lock = new();
    private FileSystemWatcher? _watcher;

    /// <summary>
    /// Raised on a thread-pool thread once changes have settled for the debounce interval.
    /// </summary>
    public event Action? Changed;

    /// <summary>
    /// Gets the directory currently watched, or <see langword="null"/>.
    /// </summary>
    public string? WatchedPath { get; private set; }

    /// <summary>
    /// Gets whether change notifications are currently being delivered for
    /// <see cref="WatchedPath"/>.
    /// </summary>
    public bool IsWatching
    {
        get
        {
            lock (_lock)
                return _watcher is { EnableRaisingEvents: true };
        }
    }

    /// <summary>
    /// Creates a watcher that coalesces bursts of events (e.g. a copy of many files) into a single
    /// <see cref="Changed"/> notification.
    /// </summary>
    /// <param name="debounce">Quiet period before <see cref="Changed"/> fires.</param>
    public LocalDirectoryWatcher(TimeSpan debounce)
    {
        _debounce = debounce;
        _debounceTimer = new Timer(_ => Changed?.Invoke(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>
    /// Starts watching <paramref name="dirPath"/>, replacing any previous directory.
    /// </summary>
    /// <returns><see langword="true"/> if notifications are now active.</returns>
    public bool Watch(string dirPath)
    {
        lock (_lock)
        {
            if (_watcher is { EnableRaisingEvents: true } && WatchedPath == dirPath)
                return true;

            StopInternal();
            WatchedPath = dirPath;
            try
            {
                FileSystemWatcher watcher = new(dirPath)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter =
                        NotifyFilters.FileName
                        | NotifyFilters.DirectoryName
                        | NotifyFilters.LastWrite
                        | NotifyFilters.Size
                        | NotifyFilters.Attributes,
                    InternalBufferSize = 64 * 1024,
                };
                watcher.Created += OnEvent;
                watcher.Deleted += OnEvent;
                watcher.Changed += OnEvent;
                watcher.Renamed += OnEvent;
                watcher.Error += OnError;
                watcher.EnableRaisingEvents = true;
                _watcher = watcher;
                return true;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // Missing directory, inotify limit reached, unsupported filesystem...
                return false;
            }
        }
    }

    /// <summary>
    /// Stops watching.
    /// </summary>
    public void Stop()
    {
        lock (_lock)
        {
            StopInternal();
            WatchedPath = null;
        }
    }

    private void StopInternal()
    {
        _debounceTimer.Change(Timeout.Infinite, Timeout.Infinite);
        if (_watcher is null)
            return;

        _watcher.EnableRaisingEvents = false;
        _watcher.Created -= OnEvent;
        _watcher.Deleted -= OnEvent;
        _watcher.Changed -= OnEvent;
        _watcher.Renamed -= OnEvent;
        _watcher.Error -= OnError;
        _watcher.Dispose();
        _watcher = null;
    }

    private void OnEvent(object sender, FileSystemEventArgs e) =>
        _debounceTimer.Change(_debounce, Timeout.InfiniteTimeSpan);

    // Buffer overflow or the watched directory vanished: events may have been lost, so report a
    // change (forcing a reload) and stop; IsWatching turns false and the caller falls back to
    // polling until the directory is watched again.
    private void OnError(object sender, ErrorEventArgs e)
    {
        lock (_lock)
            StopInternal();

        Changed?.Invoke();
    }

    public void Dispose()
    {
        Stop();
        _debounceTimer.Dispose();
    }
}
