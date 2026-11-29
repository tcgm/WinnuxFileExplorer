using FileSurfer.Core.Services.FileInformation;

namespace Tests.Core.ServiceTests;

public sealed class LocalDirectoryWatcherTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly string _dir = Directory.CreateTempSubdirectory("winnux-watch-").FullName;
    private readonly LocalDirectoryWatcher _watcher = new(TimeSpan.FromMilliseconds(150));
    private int _changes;
    private readonly SemaphoreSlim _signal = new(0);

    public LocalDirectoryWatcherTests() =>
        _watcher.Changed += () =>
        {
            Interlocked.Increment(ref _changes);
            _signal.Release();
        };

    public void Dispose()
    {
        _watcher.Dispose();
        Directory.Delete(_dir, true);
    }

    [Fact]
    public async Task ReportsNewFile()
    {
        Assert.True(_watcher.Watch(_dir));

        await File.WriteAllTextAsync(Path.Combine(_dir, "a.txt"), "x");

        Assert.True(await _signal.WaitAsync(Timeout));
    }

    [Fact]
    public async Task ReportsEditInsideExistingFile()
    {
        // Polling the directory's mtime missed this case: the directory itself doesn't change.
        string file = Path.Combine(_dir, "a.txt");
        await File.WriteAllTextAsync(file, "x");
        Assert.True(_watcher.Watch(_dir));

        await File.AppendAllTextAsync(file, "more content");

        Assert.True(await _signal.WaitAsync(Timeout));
    }

    [Fact]
    public async Task CoalescesBurstIntoOneNotification()
    {
        Assert.True(_watcher.Watch(_dir));

        for (int i = 0; i < 20; i++)
            await File.WriteAllTextAsync(Path.Combine(_dir, $"f{i}.txt"), "x");

        Assert.True(await _signal.WaitAsync(Timeout));
        await Task.Delay(600);
        Assert.Equal(1, Volatile.Read(ref _changes));
    }

    [Fact]
    public void MissingDirectory_IsNotWatched()
    {
        Assert.False(_watcher.Watch(Path.Combine(_dir, "nope")));
        Assert.False(_watcher.IsWatching);
    }

    [Fact]
    public async Task Stop_SilencesEvents()
    {
        Assert.True(_watcher.Watch(_dir));
        _watcher.Stop();

        await File.WriteAllTextAsync(Path.Combine(_dir, "a.txt"), "x");

        Assert.False(await _signal.WaitAsync(TimeSpan.FromMilliseconds(800)));
    }
}
