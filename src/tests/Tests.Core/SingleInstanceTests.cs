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
    public void NoRunningInstance_IsDetectedWithoutWaitingForTheTimeout()
    {
        // Every cold start asks; it mustn't cost the connect timeout (it used to add 500 ms).
        using SingleInstance client = new(UniquePipe());
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();

        Assert.False(client.TrySendToRunning(["/tmp"], timeoutMs: 2000));
        Assert.True(watch.ElapsedMilliseconds < 1000, $"took {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void A_socket_left_by_a_killed_instance_is_not_waited_on()
    {
        if (OperatingSystem.IsWindows())
            return; // Windows pipes vanish with their process

        string pipe = UniquePipe();
        string socketPath = Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + pipe);
        // A bound but never-listening socket: what a killed instance leaves behind.
        using (System.Net.Sockets.Socket stale = new(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified))
            stale.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(socketPath));
        try
        {
            using SingleInstance client = new(pipe);
            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            Assert.False(client.TrySendToRunning(["/tmp"], timeoutMs: 2000));
            Assert.True(watch.ElapsedMilliseconds < 1000, $"took {watch.ElapsedMilliseconds} ms");
        }
        finally
        {
            File.Delete(socketPath);
        }
    }

    [Fact]
    public void A_listening_pipe_is_found()
    {
        string pipe = UniquePipe();
        using SingleInstance server = new(pipe);
        server.StartServer(_ => { });
        bool found = false;
        for (int attempt = 0; attempt < 40 && !found; attempt++) // the server starts asynchronously
        {
            found = SingleInstance.PipeMayExist(pipe);
            if (!found)
                Thread.Sleep(50);
        }
        Assert.True(found);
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
        // The server starts asynchronously; before its pipe exists a send fails at once.
        for (int attempt = 0; attempt < 40 && !sent; attempt++)
            if (!(sent = client.TrySendToRunning(["relative-dir", "file:///tmp/x"], timeoutMs: 250)))
                Thread.Sleep(50);

        Assert.True(sent);
        string[] args = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Path.GetFullPath("relative-dir"), args[0]);
        Assert.Equal("file:///tmp/x", args[1]); // URIs pass through untouched
    }

    [Fact]
    public async Task App_flags_reach_the_running_instance_unchanged()
    {
        string pipe = UniquePipe();
        using SingleInstance server = new(pipe);
        TaskCompletionSource<string[]> received = new();
        server.StartServer(args => received.TrySetResult(args));

        using SingleInstance client = new(pipe);
        bool sent = false;
        for (int attempt = 0; attempt < 40 && !sent; attempt++)
            if (!(sent = client.TrySendToRunning([BackgroundInstance.QuitFlag], timeoutMs: 250)))
                Thread.Sleep(50);

        Assert.True(sent);
        Assert.Equal([BackgroundInstance.QuitFlag], await received.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void Disposing_the_server_closes_the_pipe()
    {
        // A copy restarting after an update stops serving first; the new process must not find
        // the old pipe and hand its launch back.
        string pipe = UniquePipe();
        SingleInstance server = new(pipe);
        server.StartServer(_ => { });
        for (int attempt = 0; attempt < 40 && !SingleInstance.PipeMayExist(pipe); attempt++)
            Thread.Sleep(50);
        Assert.True(SingleInstance.PipeMayExist(pipe));

        server.Dispose();

        Assert.False(SingleInstance.PipeMayExist(pipe));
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
            for (int attempt = 0; attempt < 40 && !sent; attempt++)
                if (!(sent = client.TrySendToRunning([], timeoutMs: 250)))
                    Thread.Sleep(50);
            Assert.True(sent);
            Assert.True(await signal.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        Assert.Equal(3, count);
    }
}
