using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;
using FileSurfer.Core.Services.FileOperations;

namespace Tests.Core;

/// <summary>
/// The progress dialog's numbers (speed, time remaining) and the byte-reporting local copier.
/// </summary>
public class ProgressCopyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winnux-copy-" + Guid.NewGuid().ToString("N"));

    public ProgressCopyTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException) { }
    }

    private string P(params string[] parts) => Path.Combine([_root, .. parts]);

    private string MakeFile(string name, int bytes)
    {
        string path = P(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Enumerable.Range(0, bytes).Select(i => (byte)i).ToArray());
        return path;
    }

    // ---- TransferStats

    [Fact]
    public void Speed_and_time_remaining_follow_the_samples()
    {
        TransferStats stats = new();
        stats.Add(TimeSpan.Zero, 0, 1000);
        stats.Add(TimeSpan.FromSeconds(1), 100, 1000);

        Assert.Equal(100, stats.BytesPerSecond, 3);
        Assert.Equal(TimeSpan.FromSeconds(9), stats.TimeRemaining);
    }

    [Fact]
    public void Speed_uses_a_sliding_window()
    {
        TransferStats stats = new();
        stats.Add(TimeSpan.Zero, 0, 10_000);
        stats.Add(TimeSpan.FromSeconds(1), 1000, 10_000); // fast start
        for (int s = 2; s <= 10; s++)
            stats.Add(TimeSpan.FromSeconds(s), 1000 + (s - 1) * 10, 10_000); // then slow

        Assert.Equal(10, stats.BytesPerSecond, 3);
    }

    [Fact]
    public void Time_remaining_is_unknown_until_bytes_move()
    {
        TransferStats stats = new();
        stats.Add(TimeSpan.Zero, 0, 1000);
        stats.Add(TimeSpan.FromSeconds(1), 0, 1000);

        Assert.Null(stats.TimeRemaining);
        Assert.Equal("Calculating...", TransferStats.FormatTimeRemaining(stats.TimeRemaining));
    }

    [Theory]
    [InlineData(3, "About 5 seconds")]
    [InlineData(42, "About 45 seconds")]
    [InlineData(58, "About 1 minute")]
    [InlineData(150, "About 3 minutes")]
    [InlineData(3600, "About 1 hour")]
    [InlineData(3900, "About 1 hour and 5 minutes")]
    [InlineData(7260, "About 2 hours and 1 minute")]
    public void Time_remaining_reads_like_explorer(int seconds, string expected) =>
        Assert.Equal(expected, TransferStats.FormatTimeRemaining(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(512, "512 bytes")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(45.3 * 1024 * 1024, "45.3 MB")]
    [InlineData(250.0 * 1024 * 1024, "250 MB")]
    public void Byte_counts_read_like_explorer(double bytes, string expected) =>
        Assert.Equal(expected, TransferStats.FormatBytes(bytes));

    // ---- LocalCopier

    [Fact]
    public void Stream_copy_reports_every_byte_and_keeps_the_timestamp()
    {
        string src = MakeFile("a.bin", 3 * 1024 * 1024 + 17);
        DateTime stamp = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(src, stamp);
        ProgressReporter reporter = new();

        LocalCopier.ForStreams().CopyFile(src, P("b.bin"), reporter, CancellationToken.None);

        Assert.Equal(File.ReadAllBytes(src), File.ReadAllBytes(P("b.bin")));
        Assert.Equal(new FileInfo(src).Length, reporter.DoneBytes);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(P("b.bin")));
    }

    [Fact]
    public void Stream_copy_never_overwrites()
    {
        string src = MakeFile("a.bin", 10);
        string dest = MakeFile("b.bin", 3);

        Assert.Throws<IOException>(() =>
            LocalCopier.ForStreams().CopyFile(src, dest, new ProgressReporter(), CancellationToken.None)
        );
        Assert.Equal(3, new FileInfo(dest).Length);
    }

    [Fact]
    public void Cancelled_copy_leaves_no_partial_file()
    {
        string src = MakeFile("a.bin", 4 * 1024 * 1024);
        using CancellationTokenSource cts = new();
        ProgressReporter reporter = new();
        // Cancel once the copy has started, i.e. after the destination was created.
        FileCopier cancelHalfway = (s, d, r, ct) =>
        {
            cts.Cancel();
            LocalCopier.StreamCopy(s, d, r, ct);
        };

        Assert.ThrowsAny<OperationCanceledException>(() =>
            new LocalCopier(cancelHalfway, false).CopyFile(src, P("b.bin"), reporter, cts.Token)
        );
        Assert.False(File.Exists(P("b.bin")));
    }

    [Fact]
    public void Directory_copy_copies_the_tree_and_measures_it()
    {
        MakeFile(Path.Combine("tree", "one.txt"), 100);
        MakeFile(Path.Combine("tree", "sub", "two.txt"), 250);
        Directory.CreateDirectory(P("tree", "empty"));
        LocalCopier copier = LocalCopier.ForStreams();
        ProgressReporter reporter = new();

        Assert.Equal(350, copier.MeasureBytes([P("tree")], CancellationToken.None));
        copier.CopyDirectory(P("tree"), P("copy"), reporter, CancellationToken.None);

        Assert.Equal(100, new FileInfo(P("copy", "one.txt")).Length);
        Assert.Equal(250, new FileInfo(P("copy", "sub", "two.txt")).Length);
        Assert.True(Directory.Exists(P("copy", "empty")));
        Assert.Equal(350, reporter.DoneBytes);
    }

    [Fact]
    public void Failed_directory_copy_removes_the_partial_destination()
    {
        MakeFile(Path.Combine("tree", "one.txt"), 10);
        MakeFile(Path.Combine("tree", "two.txt"), 10);
        int calls = 0;
        FileCopier failSecond = (s, d, r, ct) =>
        {
            if (++calls == 2)
                throw new IOException("disk full");
            LocalCopier.StreamCopy(s, d, r, ct);
        };

        Assert.Throws<IOException>(() =>
            new LocalCopier(failSecond, false).CopyDirectory(P("tree"), P("copy"), new ProgressReporter(), CancellationToken.None)
        );
        Assert.False(Directory.Exists(P("copy")));
        Assert.True(File.Exists(P("tree", "one.txt")));
    }

    [Fact]
    public void Pause_blocks_the_copy_until_resumed()
    {
        string src = MakeFile("a.bin", 1024);
        ProgressReporter reporter = new() { IsPaused = true };
        Task copy = Task.Run(() => LocalCopier.ForStreams().CopyFile(src, P("b.bin"), reporter, CancellationToken.None));

        Assert.False(copy.Wait(300));
        reporter.IsPaused = false;
        Assert.True(copy.Wait(5000));
        Assert.True(File.Exists(P("b.bin")));
    }

    [Fact]
    public void Cancelling_while_paused_stops_the_copy()
    {
        string src = MakeFile("a.bin", 1024);
        using CancellationTokenSource cts = new();
        ProgressReporter reporter = new() { IsPaused = true };
        Task copy = Task.Run(() => LocalCopier.ForStreams().CopyFile(src, P("b.bin"), reporter, cts.Token));

        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => copy.GetAwaiter().GetResult());
        Assert.False(File.Exists(P("b.bin")));
    }

    [Fact]
    public void Symlinks_are_recreated_on_unix()
    {
        if (OperatingSystem.IsWindows())
            return;

        MakeFile(Path.Combine("tree", "real.txt"), 5);
        File.CreateSymbolicLink(P("tree", "link.txt"), "real.txt");
        Directory.CreateSymbolicLink(P("tree", "loop"), ".");
        LocalCopier copier = LocalCopier.ForStreams();

        Assert.Equal(5, copier.MeasureBytes([P("tree")], CancellationToken.None));
        copier.CopyDirectory(P("tree"), P("copy"), new ProgressReporter(), CancellationToken.None);

        Assert.Equal("real.txt", new FileInfo(P("copy", "link.txt")).LinkTarget);
        Assert.Equal(".", new DirectoryInfo(P("copy", "loop")).LinkTarget);
    }

    // ---- LocalProgressFileIo moves

    [Fact]
    public void Move_across_volumes_copies_then_deletes_the_source()
    {
        MakeFile(Path.Combine("tree", "one.txt"), 10);
        Directory.CreateDirectory(P("dest"));
        LocalProgressFileIo io = new(LocalCopier.ForStreams(), sameVolume: (_, _) => false);
        ProgressReporter reporter = new();

        IResult result = io.MoveDirTo(P("tree"), P("dest"), reporter, CancellationToken.None);

        Assert.True(result.IsOk);
        Assert.False(Directory.Exists(P("tree")));
        Assert.True(File.Exists(P("dest", "tree", "one.txt")));
        Assert.Equal(10, reporter.DoneBytes);
    }

    [Fact]
    public void Failed_move_across_volumes_keeps_the_source()
    {
        MakeFile(Path.Combine("tree", "one.txt"), 10);
        Directory.CreateDirectory(P("dest"));
        FileCopier fail = (_, _, _, _) => throw new IOException("disk full");
        LocalProgressFileIo io = new(new LocalCopier(fail, false), sameVolume: (_, _) => false);

        IResult result = io.MoveDirTo(P("tree"), P("dest"), new ProgressReporter(), CancellationToken.None);

        Assert.False(result.IsOk);
        Assert.True(File.Exists(P("tree", "one.txt")));
        Assert.False(Directory.Exists(P("dest", "tree")));
    }
}
