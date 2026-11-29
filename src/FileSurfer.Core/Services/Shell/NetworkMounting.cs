using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;

namespace FileSurfer.Core.Services.Shell;

/// <summary>
/// What a network location asked for before it can be mounted.
/// </summary>
/// <param name="Message">The server's explanation ("Enter password for share “media” on “nas”").</param>
/// <param name="NeedsUser">Whether a user name is asked for.</param>
/// <param name="NeedsDomain">Whether a domain (workgroup) is asked for.</param>
/// <param name="DefaultUser">The suggested user name.</param>
/// <param name="DefaultDomain">The suggested domain.</param>
/// <param name="Retry">Whether a previous answer was refused.</param>
public sealed record NetworkAuthRequest(
    string Message,
    bool NeedsUser,
    bool NeedsDomain,
    string DefaultUser,
    string DefaultDomain,
    bool Retry
);

/// <summary>
/// The answers to a <see cref="NetworkAuthRequest"/>. Used once, never stored.
/// </summary>
public sealed record NetworkCredentials(string User, string Domain, string Password);

/// <summary>
/// Mounts network locations typed in the address bar (smb://, sftp://, ftp://, dav://...) and
/// returns the local folder they appear at.
/// </summary>
public interface INetworkMounter
{
    /// <summary>
    /// Gets whether <paramref name="uri"/> is a network location this mounter handles.
    /// </summary>
    public bool CanMount(string uri);

    /// <summary>
    /// Mounts <paramref name="uri"/> (or finds it already mounted), asking
    /// <paramref name="askCredentials"/> when the server wants a login; returns the local path.
    /// </summary>
    public Task<ValueResult<string>> MountAsync(
        string uri,
        Func<NetworkAuthRequest, Task<NetworkCredentials?>> askCredentials,
        CancellationToken ct
    );

    /// <summary>
    /// Gets whether the platform has its own Map network drive / Disconnect network drive
    /// dialogs (Windows).
    /// </summary>
    public bool CanMapDrives => false;

    /// <summary>
    /// Shows the platform's Map Network Drive dialog over <paramref name="owner"/>.
    /// </summary>
    public IResult MapNetworkDrive(nint owner) => SimpleResult.Error("Mapping network drives isn't supported here.");

    /// <summary>
    /// Shows the platform's Disconnect Network Drives dialog over <paramref name="owner"/>.
    /// </summary>
    public IResult DisconnectNetworkDrive(nint owner) => SimpleResult.Error("Mapping network drives isn't supported here.");
}

/// <summary>
/// Recognizes network location URIs.
/// </summary>
public static partial class NetworkUri
{
    [GeneratedRegex(@"^(smb|sftp|ssh|ftp|ftps|dav|davs|afp|nfs|mtp|webdav|webdavs)://\S+$", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();

    /// <summary>
    /// Gets whether <paramref name="text"/> is a network location (and not a local path or
    /// file:// URI).
    /// </summary>
    public static bool IsNetwork(string text) => Pattern().IsMatch(text.Trim());
}
