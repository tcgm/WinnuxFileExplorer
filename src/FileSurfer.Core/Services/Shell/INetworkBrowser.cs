using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;

namespace FileSurfer.Core.Services.Shell;

/// <summary>
/// A computer or a shared folder on the network. <see cref="Path"/> is what opening it goes to:
/// a computer's host path ("smb://nas", "\\nas"), or a share that opens like any folder
/// ("smb://nas/media", "\\nas\media").
/// </summary>
public sealed record NetworkPlace(string Name, string Path);

/// <summary>
/// Explorer's Network node: discovers the computers on the local network and lists their shared
/// folders (Linux: GVfs; Windows: the network provider).
/// </summary>
public interface INetworkBrowser
{
    /// <summary>
    /// Lists the computers found on the network.
    /// </summary>
    public Task<IReadOnlyList<NetworkPlace>> GetComputersAsync(CancellationToken ct);

    /// <summary>
    /// Gets whether <paramref name="path"/> is a computer (not yet one of its shares).
    /// </summary>
    public bool IsComputerPath(string path);

    /// <summary>
    /// Lists the shared folders of the computer at <paramref name="computerPath"/>.
    /// </summary>
    public Task<ValueResult<IReadOnlyList<NetworkPlace>>> GetSharesAsync(string computerPath, CancellationToken ct);
}
