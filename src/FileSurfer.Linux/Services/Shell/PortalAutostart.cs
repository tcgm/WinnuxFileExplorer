using System;
using System.IO;
using System.Threading.Tasks;
using FileSurfer.Core;
using FileSurfer.Core.Services.Shell;
using Tmds.DBus.Protocol;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// The Flatpak's login entry. A sandboxed app can't write the host's autostart folder itself:
/// it asks the Background portal (<c>org.freedesktop.portal.Background.RequestBackground</c>),
/// which writes or removes <c>~/.config/autostart/&lt;app id&gt;.desktop</c> running
/// <c>flatpak run</c> with the given command line. The desktop may ask the user once whether the
/// app may run in the background; the answer is remembered, so the request isn't repeated while
/// the entry is already as wanted.
/// </summary>
public sealed class PortalAutostart : IAutostart
{
    /// <summary>
    /// The command inside the sandbox (the manifest's <c>command</c>).
    /// </summary>
    public const string Command = "winnuxexplorer";

    private const string PortalService = "org.freedesktop.portal.Desktop";
    private const string PortalPath = "/org/freedesktop/portal/desktop";

    // A dialog may be waiting on the user; the portal cancels a request whose caller has left
    // the bus, so the connection stays open until the answer (or this long).
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromMinutes(10);

    private readonly string _entryPath;

    /// <param name="appId">The Flatpak app id (<c>FLATPAK_ID</c>).</param>
    /// <param name="hostConfigHome">The host's config folder, where the portal writes the entry;
    /// by default <c>~/.config</c> (the sandbox's own <c>XDG_CONFIG_HOME</c> is elsewhere).</param>
    public PortalAutostart(string appId, string? hostConfigHome = null)
    {
        hostConfigHome ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
            ".config"
        );
        _entryPath = Path.Combine(hostConfigHome, "autostart", appId + ".desktop");
    }

    /// <summary>
    /// The entry the portal writes.
    /// </summary>
    public string EntryPath => _entryPath;

    /// <summary>
    /// The command line asked for (inside the sandbox).
    /// </summary>
    public static string[] CommandLine => [Command, BackgroundInstance.BackgroundFlag];

    /// <summary>
    /// Whether the portal must be asked: the entry (readable through the host filesystem) isn't
    /// already as wanted. Unreadable counts as "ask"; a refused request leaves no entry, and the
    /// portal answers a repeat from its stored permission without asking again.
    /// </summary>
    public bool NeedsRequest(bool autostart)
    {
        try
        {
            if (!File.Exists(_entryPath))
                return autostart;
            if (!autostart)
                return true;
            string entry = File.ReadAllText(_entryPath);
            // one the user turned off in their desktop's startup settings stays off
            return !entry.Contains(BackgroundInstance.BackgroundFlag, StringComparison.Ordinal)
                && !XdgAutostart.TurnedOff(entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public void Enable(string executablePath) => Request(autostart: true);

    public void Disable() => Request(autostart: false);

    private void Request(bool autostart)
    {
        if (NeedsRequest(autostart))
            _ = RequestAsync(autostart);
    }

    private static async Task RequestAsync(bool autostart)
    {
        try
        {
            if (Address.Session is not { } address)
                return;
            using Connection connection = new(address);
            await connection.ConnectAsync().ConfigureAwait(false);

            string token = "winnux" + Guid.NewGuid().ToString("N");
            TaskCompletionSource answered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using IDisposable subscription = await connection
                .AddMatchAsync<object?>(
                    new MatchRule
                    {
                        Type = MessageType.Signal,
                        Interface = "org.freedesktop.portal.Request",
                        Member = "Response",
                        Path = RequestPath(connection.UniqueName ?? "", token),
                    },
                    static (_, _) => null,
                    (_, _, _, state) => ((TaskCompletionSource)state!).TrySetResult(),
                    readerState: null,
                    handlerState: answered,
                    emitOnCapturedContext: false
                )
                .ConfigureAwait(false);

            await connection.CallMethodAsync(CreateCall(connection, token, autostart)).ConfigureAwait(false);
            await Task.WhenAny(answered.Task, Task.Delay(AnswerTimeout)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // no portal (or no bus): the app still runs; windows are fast while it does
        }
    }

    /// <summary>
    /// The portal's request object for <paramref name="token"/>: the caller's unique bus name
    /// without its colon, dots made underscores.
    /// </summary>
    public static string RequestPath(string uniqueName, string token) =>
        $"{PortalPath}/request/{uniqueName.TrimStart(':').Replace('.', '_')}/{token}";

    // MessageWriter is a ref struct, so the message is built outside the async method.
    private static MessageBuffer CreateCall(Connection connection, string token, bool autostart)
    {
        using MessageWriter writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: PortalService,
            path: PortalPath,
            @interface: "org.freedesktop.portal.Background",
            member: "RequestBackground",
            signature: "sa{sv}"
        );
        writer.WriteString(""); // no parent window: the login start has none
        ArrayStart options = writer.WriteDictionaryStart();
        writer.WriteDictionaryEntryStart();
        writer.WriteString("handle_token");
        writer.WriteVariantString(token);
        writer.WriteDictionaryEntryStart();
        writer.WriteString("reason");
        writer.WriteVariantString("Keep Winnux Explorer ready so its windows open instantly");
        writer.WriteDictionaryEntryStart();
        writer.WriteString("autostart");
        writer.WriteVariantBool(autostart);
        writer.WriteDictionaryEntryStart();
        writer.WriteString("commandline");
        writer.WriteSignature("as");
        writer.WriteArray(CommandLine);
        writer.WriteDictionaryEntryStart();
        writer.WriteString("dbus-activatable");
        writer.WriteVariantBool(false);
        writer.WriteDictionaryEnd(options);
        return writer.CreateMessage();
    }
}
