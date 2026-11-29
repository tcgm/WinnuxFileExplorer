using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FileSurfer.Core;
using Tmds.DBus.Protocol;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// Provides <c>org.freedesktop.FileManager1</c> on the session bus: the interface browsers and
/// other apps call for "Show in folder" (ShowItems), opening folders (ShowFolders) and an item's
/// properties (ShowItemProperties).
/// </summary>
/// <remarks>
/// The bus name is only claimed when Winnux is the default file manager (the default app for
/// <c>inode/directory</c>), and never taken from a running file manager that already owns it.
/// </remarks>
public sealed class FileManager1Service : IMethodHandler, IDisposable
{
    public const string BusName = "org.freedesktop.FileManager1";
    public const string ObjectPath = "/org/freedesktop/FileManager1";
    private const string DesktopId = "io.github.tcgm.WinnuxExplorer.desktop";
    private const uint DoNotQueue = 4;
    private const uint PrimaryOwner = 1;

    private const string IntrospectXml = """
        <interface name="org.freedesktop.FileManager1">
          <method name="ShowFolders"><arg type="as" name="URIs" direction="in"/><arg type="s" name="StartupId" direction="in"/></method>
          <method name="ShowItems"><arg type="as" name="URIs" direction="in"/><arg type="s" name="StartupId" direction="in"/></method>
          <method name="ShowItemProperties"><arg type="as" name="URIs" direction="in"/><arg type="s" name="StartupId" direction="in"/></method>
        </interface>
        """;

    private readonly IFileManagerHost _host;
    private Connection? _connection;

    private FileManager1Service(IFileManagerHost host) => _host = host;

    public string Path => ObjectPath;

    /// <summary>
    /// Starts the service in the background if Winnux is the default file manager. Failures (no
    /// session bus, name taken) are silent: the app works without it.
    /// </summary>
    public static FileManager1Service? StartIfDefault(IFileManagerHost host, Func<string?> defaultFileManagerId)
    {
        string? id;
        try
        {
            id = defaultFileManagerId();
        }
        catch (Exception)
        {
            return null;
        }
        if (!IsWinnux(id))
            return null;

        FileManager1Service service = new(host);
        _ = service.StartAsync();
        return service;
    }

    /// <summary>
    /// Gets whether a desktop-file id is Winnux's.
    /// </summary>
    public static bool IsWinnux(string? desktopId) =>
        desktopId is not null
        && (desktopId.Equals(DesktopId, StringComparison.OrdinalIgnoreCase)
            || desktopId.Contains("winnux", StringComparison.OrdinalIgnoreCase));

    private async Task StartAsync()
    {
        try
        {
            if (Address.Session is not { } address)
                return;

            Connection connection = new(address);
            await connection.ConnectAsync().ConfigureAwait(false);
            connection.AddMethodHandler(this);
            _connection = connection;

            uint reply = await connection
                .CallMethodAsync(RequestName(connection), static (m, _) => m.GetBodyReader().ReadUInt32(), null)
                .ConfigureAwait(false);
            if (reply != PrimaryOwner)
            {
                // Another file manager is serving the name; leave it alone.
                connection.Dispose();
                _connection = null;
            }
        }
        catch (Exception)
        {
            _connection?.Dispose();
            _connection = null;
        }
    }

    // MessageWriter is a ref struct, so the message is built outside the async method.
    private static MessageBuffer RequestName(Connection connection)
    {
        using MessageWriter writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: "org.freedesktop.DBus",
            path: "/org/freedesktop/DBus",
            @interface: "org.freedesktop.DBus",
            member: "RequestName",
            signature: "su"
        );
        writer.WriteString(BusName);
        writer.WriteUInt32(DoNotQueue);
        return writer.CreateMessage();
    }

    public bool RunMethodHandlerSynchronously(Message message) => true;

    public ValueTask HandleMethodAsync(MethodContext context)
    {
        Message request = context.Request;
        string? member = request.MemberAsString;
        string? @interface = request.InterfaceAsString;

        if (@interface == "org.freedesktop.DBus.Introspectable" && member == "Introspect")
        {
            context.ReplyIntrospectXml([System.Text.Encoding.UTF8.GetBytes(IntrospectXml)]);
            return default;
        }

        if (@interface != BusName || member is not ("ShowFolders" or "ShowItems" or "ShowItemProperties"))
        {
            context.ReplyError("org.freedesktop.DBus.Error.UnknownMethod", $"Unknown method {member}.");
            return default;
        }

        List<string> paths;
        try
        {
            Reader reader = request.GetBodyReader();
            paths = reader
                .ReadArrayOfString()
                .Select(StartupArgs.ToLocalPath)
                .OfType<string>()
                .ToList();
        }
        catch (Exception)
        {
            context.ReplyError("org.freedesktop.DBus.Error.InvalidArgs", "Expected (as URIs, s StartupId).");
            return default;
        }

        switch (member)
        {
            case "ShowFolders":
                _host.ShowFolders(paths);
                break;
            case "ShowItems":
                _host.ShowItems(paths, showProperties: false);
                break;
            default:
                _host.ShowItems(paths, showProperties: true);
                break;
        }

        if (!context.NoReplyExpected)
        {
            using MessageWriter writer = context.CreateReplyWriter(null);
            context.Reply(writer.CreateMessage());
        }
        return default;
    }

    public void Dispose() => _connection?.Dispose();
}
