using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileSurfer.Core.Models;

namespace FileSurfer.Linux.Models.FileInformation;

/// <summary>
/// Network locations and devices the desktop has mounted through GVfs (GNOME, Cinnamon, MATE,
/// XFCE...): <c>$XDG_RUNTIME_DIR/gvfs/&lt;scheme&gt;:key=value,...</c>, such as
/// <c>smb-share:server=nas,share=media</c> or <c>sftp:host=box,user=ana</c>. They are shown as
/// Explorer's "Network locations" with GNOME's names ("media on nas").
/// </summary>
public static class GvfsMounts
{
    /// <summary>
    /// Gets the GVfs FUSE directory of the current user, or null if there is none.
    /// </summary>
    public static string? Directory()
    {
        string? runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrEmpty(runtime))
            return null;
        string dir = Path.Combine(runtime, "gvfs");
        return System.IO.Directory.Exists(dir) ? dir : null;
    }

    /// <summary>
    /// Lists the mounts under <paramref name="gvfsDir"/> as network drive entries.
    /// </summary>
    public static IReadOnlyList<DriveEntryInfo> List(string? gvfsDir)
    {
        if (gvfsDir is null)
            return [];
        try
        {
            return System.IO.Directory
                .EnumerateDirectories(gvfsDir)
                .Select(path => new DriveEntryInfo(path, DisplayName(Path.GetFileName(path))) { IsNetwork = true })
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Turns a GVfs mount name into the name file managers show: "media on nas" for an SMB
    /// share, "ana on box" for SFTP, the device name for phones and cameras.
    /// </summary>
    public static string DisplayName(string mountName)
    {
        int colon = mountName.IndexOf(':');
        if (colon <= 0)
            return mountName;

        string scheme = mountName[..colon];
        Dictionary<string, string> keys = new(StringComparer.Ordinal);
        foreach (string pair in mountName[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq > 0)
                keys[pair[..eq]] = Uri.UnescapeDataString(pair[(eq + 1)..]);
        }

        string? Get(string key) => keys.TryGetValue(key, out string? value) && value.Length > 0 ? value : null;
        string? host = Get("host") ?? Get("server");

        return scheme switch
        {
            "smb-share" when Get("share") is { } share && host is not null => $"{share} on {host}",
            "smb-server" when host is not null => $"Windows shares on {host}",
            "afp-volume" when Get("volume") is { } volume && host is not null => $"{volume} on {host}",
            "sftp" or "ftp" or "ftps" or "dav" or "davs" when host is not null
                => Get("user") is { } user ? $"{user} on {host}" : host,
            "mtp" or "gphoto2" when host is not null => DeviceName(host),
            "google-drive" => "Google Drive",
            "onedrive" => "OneDrive",
            "nfs" when host is not null => host,
            _ => host is not null ? $"{host} ({scheme})" : mountName,
        };
    }

    // "SAMSUNG_Android_R58M12345" -> "SAMSUNG Android"; a trailing serial number is dropped.
    private static string DeviceName(string host)
    {
        string[] parts = host.Replace('-', '_').Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1 && parts[^1].Any(char.IsDigit) && parts[^1].Length >= 6)
            parts = parts[..^1];
        return parts.Length == 0 ? host : string.Join(' ', parts);
    }
}
