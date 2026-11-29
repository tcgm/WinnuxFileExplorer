using FileSurfer.Core;

namespace Tests.Core;

public sealed class SingleInstanceTests
{
    private static string UniquePipe() => "winnux-test-" + Guid.NewGuid().ToString("N");

    [Fact]
    public void NoRunningInstance_SendFails()
    {
        using SingleInstance client = new(UniquePipe());

        Assert.False(client.TrySendToRunning(["/tmp"], timeoutMs: 200));
    }

    [Fact]
    public async Task RunningInstance_ReceivesArgsAsAbsolutePaths()
    {
        string pipe = UniquePipe();
        using SingleInstance server = new(pipe);
        TaskCompletionSource<string[]> received = new();
        server.StartServer(args => received.TrySetResult(args));

        using SingleInstance client = new(pipe);
        bool sent = false;
        for (int attempt = 0; attempt < 20 && !sent; attempt++) // server starts asynchronously
            sent = client.TrySendToRunning(["relative-dir", "file:///tmp/x"], timeoutMs: 250);

        Assert.True(sent);
        string[] args = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Path.GetFullPath("relative-dir"), args[0]);
        Assert.Equal("file:///tmp/x", args[1]); // URIs pass through untouched
    }

    [Fact]
    public async Task Server_HandlesSeveralLaunches()
    {
        string pipe = UniquePipe();
        using SingleInstance server = new(pipe);
        int count = 0;
        SemaphoreSlim signal = new(0);
        server.StartServer(_ =>
        {
            Interlocked.Increment(ref count);
            signal.Release();
        });

        using SingleInstance client = new(pipe);
        for (int i = 0; i < 3; i++)
        {
            bool sent = false;
            for (int attempt = 0; attempt < 20 && !sent; attempt++)
                sent = client.TrySendToRunning([], timeoutMs: 250);
            Assert.True(sent);
            Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        Assert.Equal(3, count);
    }
}
