using System.Diagnostics.CodeAnalysis;
using System.Threading;
using Avalonia.Threading;
using FileSurfer.Core.Views.Dialogs;
using ReactiveUI;

namespace FileSurfer.Core.Services.Dialogs;

/// <summary>
/// Reports operation progress information to the UI.
/// </summary>
[
    SuppressMessage(
        "ReSharper",
        "UnusedMember.Global",
        Justification = $"Data used by {nameof(Views.Dialogs.CombinedProgressWindow)}"
    ),
    SuppressMessage("Performance", "CA1822:Mark members as static"),
]
public sealed class ProgressReporter : ReactiveObject
{
    /// <summary>
    /// Gets a reporter instance for operations that do not require visible progress.
    /// </summary>
    public static ProgressReporter None => new();

    /// <summary>
    /// Gets the normalized maximum progress value.
    /// </summary>
    public double Maximum => 1.0;

    /// <summary>
    /// Gets the normalized minimum progress value.
    /// </summary>
    public double Minimum => 0.0;

    /// <summary>
    /// Gets or sets whether progress should be displayed as indeterminate.
    /// </summary>
    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        set => this.RaiseAndSetIfChanged(ref _isIndeterminate, value);
    }
    private bool _isIndeterminate = true;

    /// <summary>
    /// Gets the current normalized progress fraction.
    /// </summary>
    public double Fraction
    {
        get => _fraction;
        private set => this.RaiseAndSetIfChanged(ref _fraction, value);
    }
    private double _fraction = 0.0;

    /// <summary>
    /// Gets the label of the item currently being processed.
    /// </summary>
    public string? CurrentItem
    {
        get => _currentItem;
        private set => this.RaiseAndSetIfChanged(ref _currentItem, value);
    }
    private string? _currentItem;

    /// <summary>
    /// Reports a progress update to the UI thread.
    /// </summary>
    /// <param name="fraction">
    /// Normalized progress value, typically between <see cref="Minimum"/> and <see cref="Maximum"/>.
    /// </param>
    /// <param name="item">
    /// Optional label describing the current item being processed.
    /// </param>
    public void Report(double fraction, string? item = null)
    {
        Dispatcher.UIThread.Post(
            () =>
            {
                // With a byte total the dialog derives the fraction from bytes instead.
                if (!HasByteTotal)
                    Fraction = fraction;
                CurrentItem = item;
            },
            DispatcherPriority.Background
        );
    }

    /// <summary>
    /// Sets the displayed fraction directly (UI thread); used by the dialog in byte mode.
    /// </summary>
    public void SetFraction(double fraction) => Fraction = fraction;

    // ---- Byte progress (copies and cross-volume moves). Written from the worker thread, read by
    // the dialog's timer, so these are plain interlocked counters rather than reactive properties.
    private long _totalBytes;
    private long _doneBytes;

    /// <summary>
    /// Gets whether the operation announced how many bytes it will transfer.
    /// </summary>
    public bool HasByteTotal => Interlocked.Read(ref _totalBytes) > 0;

    /// <summary>
    /// Gets the total number of bytes the operation will transfer (0 if unknown).
    /// </summary>
    public long TotalBytes => Interlocked.Read(ref _totalBytes);

    /// <summary>
    /// Gets the number of bytes transferred so far.
    /// </summary>
    public long DoneBytes => Interlocked.Read(ref _doneBytes);

    /// <summary>
    /// Announces how many bytes the operation will transfer; progress then follows bytes rather
    /// than item counts.
    /// </summary>
    public void BeginBytes(long totalBytes)
    {
        Interlocked.Exchange(ref _doneBytes, 0);
        Interlocked.Exchange(ref _totalBytes, totalBytes);
        if (totalBytes > 0)
            Dispatcher.UIThread.Post(() => IsIndeterminate = false, DispatcherPriority.Background);
    }

    /// <summary>
    /// Records <paramref name="bytes"/> more bytes transferred. Cheap; call it per chunk.
    /// </summary>
    public void AddBytes(long bytes) => Interlocked.Add(ref _doneBytes, bytes);

    // ---- Item counts ("Items remaining").
    private int _totalItems;
    private int _doneItems;

    /// <summary>
    /// Gets the number of top-level items the operation processes (0 if unknown).
    /// </summary>
    public int TotalItems => Volatile.Read(ref _totalItems);

    /// <summary>
    /// Gets the number of top-level items finished so far.
    /// </summary>
    public int DoneItems => Volatile.Read(ref _doneItems);

    internal void SetItems(int done, int total)
    {
        Volatile.Write(ref _totalItems, total);
        Volatile.Write(ref _doneItems, done);
    }

    // ---- Pause. The operation calls WaitIfPaused between chunks and between items.
    private readonly ManualResetEventSlim _running = new(true);

    /// <summary>
    /// Gets whether the operation checks <see cref="WaitIfPaused"/>, so the dialog can offer Pause.
    /// </summary>
    public bool CanPause
    {
        get => _canPause;
        private set => this.RaiseAndSetIfChanged(ref _canPause, value);
    }
    private bool _canPause;

    /// <summary>
    /// Gets or sets whether the operation is paused (set from the UI thread).
    /// </summary>
    public bool IsPaused
    {
        get => !_running.IsSet;
        set
        {
            if (value == IsPaused)
                return;
            if (value)
                _running.Reset();
            else
                _running.Set();
            this.RaisePropertyChanged();
        }
    }

    /// <summary>
    /// Marks the operation as pausable; posted so it can be called from the worker thread.
    /// </summary>
    public void EnablePause() =>
        Dispatcher.UIThread.Post(() => CanPause = true, DispatcherPriority.Background);

    /// <summary>
    /// Blocks the calling (worker) thread while the operation is paused.
    /// </summary>
    /// <exception cref="System.OperationCanceledException">
    /// <paramref name="ct"/> was cancelled while paused.
    /// </exception>
    public void WaitIfPaused(CancellationToken ct)
    {
        if (!_running.IsSet)
            _running.Wait(ct);
    }

    /// <summary>
    /// Reports progress in indeterminate mode with an optional current-item label.
    /// </summary>
    /// <param name="item">
    /// Optional label describing the current item being processed.
    /// </param>
    public void ReportIndeterminate(string? item = null) => Report(double.NaN, item);
}

/// <summary>
/// Convenience wrapper that forces indeterminate progress reporting.
/// </summary>
public sealed class IndeterminateReporter
{
    private readonly ProgressReporter _progressReporter;

    /// <summary>
    /// Initializes an indeterminate progress wrapper over an existing reporter.
    /// </summary>
    /// <param name="progressReporter">
    /// Underlying reporter to receive indeterminate updates.
    /// </param>
    public IndeterminateReporter(ProgressReporter progressReporter)
    {
        _progressReporter = progressReporter;
        _progressReporter.IsIndeterminate = true;
    }

    /// <summary>
    /// Reports an item label while keeping progress in indeterminate mode.
    /// </summary>
    /// <param name="item">
    /// Item description to surface in the UI.
    /// </param>
    public void ReportItem(string? item) => _progressReporter.ReportIndeterminate(item);
}

/// <summary>
/// Convenience wrapper that reports determinate progress based on completed-item counts.
/// </summary>
public sealed class CountingReporter
{
    private readonly ProgressReporter _progressReporter;
    private readonly double _totalCount;
    private long _finishedCount = 0;

    /// <summary>
    /// Initializes a counting progress wrapper with a fixed total item count.
    /// </summary>
    /// <param name="progressReporter">
    /// Underlying reporter to receive determinate progress updates.
    /// </param>
    /// <param name="totalCount">
    /// Total number of items expected.
    /// </param>
    public CountingReporter(ProgressReporter progressReporter, long totalCount)
    {
        _progressReporter = progressReporter;
        _totalCount = totalCount == 0 ? 1.0 : totalCount;
        _progressReporter.IsIndeterminate = false;
        _progressReporter.SetItems(0, (int)totalCount);
    }

    /// <summary>
    /// Reports the current item and advances the completed-item counter by one.
    /// </summary>
    /// <param name="item">
    /// Optional label describing the current item being processed.
    /// </param>
    public void ReportItem(string? item = null)
    {
        _progressReporter.Report(_finishedCount / _totalCount, item);
        _progressReporter.SetItems((int)_finishedCount, (int)_totalCount);
        _finishedCount++;
    }
}
