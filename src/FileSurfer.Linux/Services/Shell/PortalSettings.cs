using System;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// Reads desktop settings through the Settings portal
/// (<c>org.freedesktop.portal.Settings</c>). Inside a Flatpak this is how the host's settings
/// are seen: <c>gsettings</c> there reads the sandbox's own (default) values.
/// </summary>
public static class PortalSettings
{
    private const string PortalService = "org.freedesktop.portal.Desktop";
    private const string PortalPath = "/org/freedesktop/portal/desktop";
    private const string Interface = "org.freedesktop.portal.Settings";

    /// <summary>
    /// A string setting, e.g. <c>("org.gnome.desktop.interface", "icon-theme")</c>; null when
    /// there is no portal, it doesn't have the setting, or it doesn't answer within
    /// <paramref name="timeout"/>.
    /// </summary>
    public static string? ReadString(string @namespace, string key, TimeSpan timeout)
    {
        try
        {
            Task<string?> read = ReadStringAsync(@namespace, key);
            return read.Wait(timeout) ? read.Result : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<string?> ReadStringAsync(string @namespace, string key)
    {
        if (Address.Session is not { } address)
            return null;
        using Connection connection = new(address);
        await connection.ConnectAsync().ConfigureAwait(false);
        try
        {
            return await connection
                .CallMethodAsync(CreateCall(connection, "ReadOne", @namespace, key), static (m, _) => ReadVariantString(m))
                .ConfigureAwait(false);
        }
        catch (DBusException)
        {
            // Portals before version 2 have only the deprecated Read (a variant in a variant).
            return await connection
                .CallMethodAsync(CreateCall(connection, "Read", @namespace, key), static (m, _) => ReadVariantString(m))
                .ConfigureAwait(false);
        }
    }

    private static string? ReadVariantString(Message message)
    {
        Reader reader = message.GetBodyReader();
        string signature = reader.ReadSignature().ToString();
        while (signature == "v")
            signature = reader.ReadSignature().ToString();
        return signature == "s" ? reader.ReadString() : null;
    }

    private static MessageBuffer CreateCall(Connection connection, string member, string @namespace, string key)
    {
        using MessageWriter writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: PortalService,
            path: PortalPath,
            @interface: Interface,
            member: member,
            signature: "ss"
        );
        writer.WriteString(@namespace);
        writer.WriteString(key);
        return writer.CreateMessage();
    }
}
