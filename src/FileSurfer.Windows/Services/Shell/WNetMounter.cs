using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Windows.Services.Shell;

/// <summary>
/// Windows' own Map Network Drive and Disconnect Network Drives dialogs (mpr.dll). UNC paths
/// (\\server\share) open directly, so no URI mounting is offered.
/// </summary>
public sealed class WNetMounter : INetworkMounter
{
    private const uint ResourceTypeDisk = 1;
    private const uint Cancelled = 0xFFFFFFFF;

    [DllImport("mpr.dll")]
    private static extern uint WNetConnectionDialog(nint hwnd, uint type);

    [DllImport("mpr.dll")]
    private static extern uint WNetDisconnectDialog(nint hwnd, uint type);

    public bool CanMount(string uri) => false;

    public Task<ValueResult<string>> MountAsync(
        string uri,
        Func<NetworkAuthRequest, Task<NetworkCredentials?>> askCredentials,
        CancellationToken ct
    ) => Task.FromResult(ValueResult<string>.Error($"\"{uri}\" can't be opened on Windows; use \\\\server\\share."));

    public bool CanMapDrives => true;

    public IResult MapNetworkDrive(nint owner) => Result(WNetConnectionDialog(owner, ResourceTypeDisk));

    public IResult DisconnectNetworkDrive(nint owner) => Result(WNetDisconnectDialog(owner, ResourceTypeDisk));

    private static IResult Result(uint code) =>
        code is 0 or Cancelled ? SimpleResult.Ok() : SimpleResult.Error(new Win32Exception((int)code).Message);
}
