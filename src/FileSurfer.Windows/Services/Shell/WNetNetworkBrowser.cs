using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Windows.Services.Shell;

/// <summary>
/// The Network folder on Windows: the computers the network provider lists in this computer's
/// workgroup or domain (WNetOpenEnum), and a computer's shared folders (NetShareEnum). Shares
/// open as ordinary \\host\share folders.
/// </summary>
[SuppressMessage("Interoperability", "SYSLIB1054", Justification = "Classic Win32 declarations.")]
public sealed class WNetNetworkBrowser : INetworkBrowser
{
    private const int ResourceContext = 5;
    private const int ResourceTypeDisk = 1;
    private const int DisplayTypeServer = 2;
    private const int NoMoreItems = 259;

    [StructLayout(LayoutKind.Sequential)]
    private struct NetResource
    {
        public int Scope;
        public int Type;
        public int DisplayType;
        public int Usage;
        public nint LocalName;
        public nint RemoteName;
        public nint Comment;
        public nint Provider;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ShareInfo1
    {
        public nint NetName;
        public uint Type;
        public nint Remark;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetOpenEnum(int scope, int type, int usage, nint netResource, out nint handle);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetEnumResource(nint handle, ref int count, nint buffer, ref int bufferSize);

    [DllImport("mpr.dll")]
    private static extern int WNetCloseEnum(nint handle);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetShareEnum(string server, int level, out nint buffer, int preferredMaxLength, out int read, out int total, ref int resume);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(nint buffer);

    public Task<IReadOnlyList<NetworkPlace>> GetComputersAsync(CancellationToken ct) =>
        Task.Run<IReadOnlyList<NetworkPlace>>(() =>
        {
            List<NetworkPlace> computers = [];
            if (WNetOpenEnum(ResourceContext, ResourceTypeDisk, 0, 0, out nint handle) != 0)
                return computers;
            int size = 16 * 1024;
            nint buffer = Marshal.AllocHGlobal(size);
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    int count = -1;
                    int bufferSize = size;
                    int result = WNetEnumResource(handle, ref count, buffer, ref bufferSize);
                    if (result != 0)
                        break; // NoMoreItems or an error
                    int stride = Marshal.SizeOf<NetResource>();
                    for (int i = 0; i < count; i++)
                    {
                        NetResource resource = Marshal.PtrToStructure<NetResource>(buffer + i * stride);
                        if (resource.DisplayType != DisplayTypeServer || Marshal.PtrToStringUni(resource.RemoteName) is not { Length: > 2 } remote)
                            continue;
                        computers.Add(new NetworkPlace(remote.TrimStart('\\'), remote));
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                _ = WNetCloseEnum(handle);
            }
            return computers;
        }, ct);

    public bool IsComputerPath(string path) => HostOf(path) is not null;

    /// <summary>
    /// \\host (no share yet) -> host.
    /// </summary>
    public static string? HostOf(string path)
    {
        if (!path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return null;
        string rest = path[2..].TrimEnd('\\');
        return rest.Length > 0 && !rest.Contains('\\') ? rest : null;
    }

    public Task<ValueResult<IReadOnlyList<NetworkPlace>>> GetSharesAsync(string computerPath, CancellationToken ct) =>
        Task.Run(() =>
        {
            if (HostOf(computerPath) is not { } host)
                return ValueResult<IReadOnlyList<NetworkPlace>>.Error($"\"{computerPath}\" isn't a computer.");
            int resume = 0;
            int status = NetShareEnum(host, 1, out nint buffer, -1, out int read, out _, ref resume);
            if (status != 0)
                return ValueResult<IReadOnlyList<NetworkPlace>>.Error(
                    new System.ComponentModel.Win32Exception(status).Message is { Length: > 0 } m ? m : $"The shared folders of \"{host}\" couldn't be listed."
                );
            try
            {
                List<NetworkPlace> shares = [];
                int stride = Marshal.SizeOf<ShareInfo1>();
                for (int i = 0; i < read; i++)
                {
                    ShareInfo1 share = Marshal.PtrToStructure<ShareInfo1>(buffer + i * stride);
                    bool disk = (share.Type & 0xFF) == 0;
                    bool special = (share.Type & 0x80000000) != 0;
                    if (disk && !special && Marshal.PtrToStringUni(share.NetName) is { Length: > 0 } name && !name.EndsWith('$'))
                        shares.Add(new NetworkPlace(name, $@"\\{host}\{name}"));
                }
                return ValueResult<IReadOnlyList<NetworkPlace>>.Ok(shares);
            }
            finally
            {
                _ = NetApiBufferFree(buffer);
            }
        }, ct);
}
