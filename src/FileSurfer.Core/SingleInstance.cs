using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FileSurfer.Core;

/// <summary>
/// Hands a new launch's arguments to an already running instance, so that launching the app
/// again (desktop icon, <c>xdg-open</c> on a folder, a browser's "Show in folder") opens a window
/// in the existing process instead of starting a second one.
/// </summary>
/// <remarks>
/// Uses a named pipe restricted to the current user (<see cref="PipeOptions.CurrentUserOnly"/>);
/// on Linux .NET backs it with a Unix domain socket.
/// </remarks>
public sealed class SingleInstance : IDisposable
{
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();

    /// <summary>
    /// Creates a handle for the pipe named <paramref name="pipeName"/>.
    /// </summary>
    public SingleInstance(string pipeName) => _pipeName = pipeName;

    /// <summary>
    /// The default pipe name: one per user.
    /// </summary>
    public static string DefaultPipeName =>
        "WinnuxExplorer-" + new string(Environment.UserName.Where(char.IsLetterOrDigit).ToArray());

    /// <summary>
    /// Tries to pass <paramref name="args"/> to a running instance.
    /// </summary>
    /// <returns><see langword="true"/> if a running instance accepted them.</returns>
    public bool TrySendToRunning(string[] args, int timeoutMs = 500)
    {
        // Connect waits out the whole timeout when nobody is listening, which every cold start
        // would pay; a missing pipe means no instance is running.
        if (!PipeMayExist(_pipeName))
            return false;

        try
        {
            using NamedPipeClientStream client = new(
                ".",
                _pipeName,
                PipeDirection.Out,
                PipeOptions.CurrentUserOnly
            );
            client.Connect(timeoutMs);

            // Relative paths mean nothing to the other process; resolve them here.
            string[] absolute = args.Select(ToAbsolute).ToArray();
            byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(absolute) + "\n");
            client.Write(payload);
            client.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether a server for <paramref name="pipeName"/> may be listening. False only when it
    /// certainly isn't. On Windows the pipe namespace is listed (which, unlike opening it, takes
    /// no connection). On Unix .NET's pipe is a socket file in the temp folder; a file left by an
    /// instance that was killed refuses connections at once, where the pipe client would keep
    /// retrying until its timeout. (An empty connection to a live server is ignored by it.)
    /// </summary>
    public static bool PipeMayExist(string pipeName)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return Directory.EnumerateFiles(@"\\.\pipe\", pipeName).Any();

            string socketPath = Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + pipeName);
            if (!File.Exists(socketPath))
                return false;
            using System.Net.Sockets.Socket probe = new(
                System.Net.Sockets.AddressFamily.Unix,
                System.Net.Sockets.SocketType.Stream,
                System.Net.Sockets.ProtocolType.Unspecified
            );
            probe.Connect(new System.Net.Sockets.UnixDomainSocketEndPoint(socketPath));
            return true;
        }
        catch (System.Net.Sockets.SocketException)
        {
            return false; // a stale socket file: nothing is listening
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true; // can't tell: try connecting
        }
    }

    private static string ToAbsolute(string arg)
    {
        if (string.IsNullOrWhiteSpace(arg) || arg.Contains("://", StringComparison.Ordinal) || arg.StartsWith("--", StringComparison.Ordinal))
            return arg;

        try
        {
            return Path.GetFullPath(arg);
        }
        catch (Exception)
        {
            return arg;
        }
    }

    /// <summary>
    /// Starts accepting launches from other processes; <paramref name="onLaunch"/> runs on a
    /// background thread with each launch's arguments.
    /// </summary>
    public void StartServer(Action<string[]> onLaunch) =>
        _serving = Task.Run(() => ServeAsync(onLaunch, _cts.Token));

    private Task? _serving;

    // The next server instance is created before the current one is disposed. On Unix all
    // instances of a pipe name share one listening socket, which closes when the last instance
    // goes away; a launch that connected in that gap would have its message silently dropped.
    private async Task ServeAsync(Action<string[]> onLaunch, CancellationToken ct)
    {
        NamedPipeServerStream? next = null;
        try
        {
            next = CreateServer();
            while (!ct.IsCancellationRequested)
            {
                NamedPipeServerStream current = next;
                next = null;
                try
                {
                    await current.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    next = CreateServer();

                    using StreamReader reader = new(current, Encoding.UTF8);
                    string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (line is not null)
                        onLaunch(JsonSerializer.Deserialize<string[]>(line) ?? []);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex) when (ex is IOException or JsonException)
                {
                    // A client that disconnected early or sent garbage; keep serving.
                }
                finally
                {
                    await current.DisposeAsync().ConfigureAwait(false);
                }
                next ??= CreateServer();
            }
        }
        catch (IOException)
        {
            // The pipe couldn't be created (e.g. another server owns the name).
        }
        finally
        {
            if (next is not null)
                await next.DisposeAsync().ConfigureAwait(false);
        }
    }

    private NamedPipeServerStream CreateServer() =>
        new(
            _pipeName,
            PipeDirection.In,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
        );

    /// <summary>
    /// Stops serving; returns once the pipe is closed (or after a second).
    /// </summary>
    public void Dispose()
    {
        _cts.Cancel();
        try
        {
            _serving?.Wait(1000);
        }
        catch (AggregateException)
        {
            // the loop ended with an error: it isn't serving either way
        }
        _cts.Dispose();
    }
}
