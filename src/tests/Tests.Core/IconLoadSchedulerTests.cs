using FileSurfer.Core.Models.FileInformation;

namespace Tests.Core;

public class IconLoadSchedulerTests
{
    [Fact]
    public async Task NeverRunsMoreThanMaxConcurrency()
    {
        IconLoadScheduler scheduler = new(3);
        int running = 0;
        int peak = 0;

        Task<string?>[] loads = Enumerable
            .Range(0, 30)
            .Select(i =>
                scheduler.RunAsync<string>(
                    async () =>
                    {
                        int now = Interlocked.Increment(ref running);
                        InterlockedMax(ref peak, now);
                        await Task.Delay(20);
                        Interlocked.Decrement(ref running);
                        return i.ToString();
                    },
                    scheduler.CurrentToken
                )
            )
            .ToArray();

        string?[] results = await Task.WhenAll(loads);

        Assert.All(results, Assert.NotNull);
        Assert.InRange(peak, 1, 3);
    }

    [Fact]
    public async Task CancelPending_SkipsQueuedLoads()
    {
        IconLoadScheduler scheduler = new(1);
        TaskCompletionSource gate = new();
        TaskCompletionSource blockerRunning = new();
        int started = 0;

        CancellationToken oldView = scheduler.CurrentToken;
        Task<string?> blocker = scheduler.RunAsync<string>(
            async () =>
            {
                Interlocked.Increment(ref started);
                blockerRunning.SetResult();
                await gate.Task;
                return "first";
            },
            oldView
        );
        Task<string?>[] queued = Enumerable
            .Range(0, 10)
            .Select(_ =>
                scheduler.RunAsync<string>(
                    () =>
                    {
                        Interlocked.Increment(ref started);
                        return Task.FromResult<string?>("queued");
                    },
                    oldView
                )
            )
            .ToArray();

        await blockerRunning.Task.WaitAsync(TimeSpan.FromSeconds(10));
        scheduler.CancelPending(); // the user navigated away
        gate.SetResult();

        Assert.Null(await blocker); // finished, but its view is gone
        Assert.All(await Task.WhenAll(queued), Assert.Null);
        Assert.Equal(1, Volatile.Read(ref started));

        // New loads for the new view still run.
        Assert.Equal(
            "new",
            await scheduler.RunAsync<string>(() => Task.FromResult<string?>("new"), scheduler.CurrentToken)
        );
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value)
            if (Interlocked.CompareExchange(ref target, value, current) == current)
                return;
    }
}
