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

    private static string ToAbsolute(string arg)
    {
        if (string.IsNullOrWhiteSpace(arg) || arg.Contains("://", StringComparison.Ordinal))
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
        _ = Task.Run(() => ServeAsync(onLaunch, _cts.Token));

    private async Task ServeAsync(Action<string[]> onLaunch, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using NamedPipeServerStream server = new(
                    _pipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
                );
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                using StreamReader reader = new(server, Encoding.UTF8);
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    continue;

                string[] args = JsonSerializer.Deserialize<string[]>(line) ?? [];
                onLaunch(args);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                // A client that disconnected early or sent garbage; keep serving.
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
