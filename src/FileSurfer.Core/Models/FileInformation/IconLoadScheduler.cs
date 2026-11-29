using System;
using System.Threading;
using System.Threading.Tasks;

namespace FileSurfer.Core.Models.FileInformation;

/// <summary>
/// Runs icon and thumbnail loads with bounded concurrency, and lets the loads of a view that is
/// being replaced be cancelled before they start.
/// </summary>
/// <remarks>
/// Each listed entry used to start its own unthrottled load, so opening a folder with thousands
/// of videos launched thousands of thumbnailer processes at once, and they kept running after
/// navigating elsewhere.
/// </remarks>
public sealed class IconLoadScheduler
{
    /// <summary>
    /// The scheduler shared by all entry view models.
    /// </summary>
    public static IconLoadScheduler Shared { get; } =
        new(Math.Clamp(Environment.ProcessorCount, 2, 6));

    private readonly SemaphoreSlim _slots;
    private readonly object _lock = new();
    private CancellationTokenSource _generation = new();

    /// <summary>
    /// Creates a scheduler that runs at most <paramref name="maxConcurrency"/> loads at a time.
    /// </summary>
    public IconLoadScheduler(int maxConcurrency) =>
        _slots = new SemaphoreSlim(maxConcurrency, maxConcurrency);

    /// <summary>
    /// Gets the token for loads belonging to the current view; it is cancelled by
    /// <see cref="CancelPending"/>.
    /// </summary>
    public CancellationToken CurrentToken
    {
        get
        {
            lock (_lock)
                return _generation.Token;
        }
    }

    /// <summary>
    /// Cancels every load requested with an earlier <see cref="CurrentToken"/> that hasn't
    /// started yet (running loads finish, but their result is discarded).
    /// </summary>
    public void CancelPending()
    {
        CancellationTokenSource old;
        lock (_lock)
        {
            old = _generation;
            _generation = new CancellationTokenSource();
        }
        // Not disposed: view models may still hold its token; cancelled sources hold nothing.
        old.Cancel();
    }

    /// <summary>
    /// Runs <paramref name="load"/> once a slot is free.
    /// </summary>
    /// <returns>
    /// The loaded value, or <see langword="null"/> if cancelled or the load failed.
    /// </returns>
    public async Task<T?> RunAsync<T>(Func<Task<T?>> load, CancellationToken ct)
        where T : class
    {
        try
        {
            await _slots.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        try
        {
            if (ct.IsCancellationRequested)
                return null;

            T? result = await Task.Run(load, ct).ConfigureAwait(false);
            return ct.IsCancellationRequested ? null : result;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _slots.Release();
        }
    }
}
