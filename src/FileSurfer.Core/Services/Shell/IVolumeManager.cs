using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FileSurfer.Core.Models;

namespace FileSurfer.Core.Services.Shell;

/// <summary>
/// A storage volume the user can browse: a mounted filesystem, or a removable one that can be
/// mounted on demand.
/// </summary>
/// <param name="Id">Backend identifier (for udisks2, the block device's object path).</param>
/// <param name="Name">Display name (label, or a generated name).</param>
/// <param name="MountPoint">Where it is mounted; <see langword="null"/> when not mounted.</param>
/// <param name="Size">Size in bytes.</param>
/// <param name="CanUnmount">Whether the user may unmount it (not a system volume).</param>
/// <param name="CanEject">Whether its drive supports eject or power-off ("Safely remove").</param>
/// <param name="IsRemovable">Whether it lives on removable media (USB stick, SD card, disc).</param>
/// <param name="IsOptical">Whether it is an optical disc.</param>
public sealed record VolumeInfo(
    string Id,
    string Name,
    string? MountPoint,
    ulong Size,
    bool CanUnmount,
    bool CanEject,
    bool IsRemovable,
    bool IsOptical
)
{
    /// <summary>
    /// Gets whether the volume is currently mounted.
    /// </summary>
    public bool IsMounted => MountPoint is not null;
}

/// <summary>
/// Lists volumes and mounts, unmounts and ejects them, reporting changes live (hotplug).
/// </summary>
public interface IVolumeManager : IDisposable
{
    /// <summary>
    /// Raised (on any thread) when volumes appear, disappear, or are mounted or unmounted.
    /// </summary>
    public event Action? VolumesChanged;

    /// <summary>
    /// Lists the volumes to show; <see langword="null"/> when the backend is unavailable, in
    /// which case callers fall back to their static drive list.
    /// </summary>
    public Task<IReadOnlyList<VolumeInfo>?> GetVolumesAsync();

    /// <summary>
    /// Mounts <paramref name="volume"/> and returns its mount point.
    /// </summary>
    public Task<ValueResult<string>> MountAsync(VolumeInfo volume);

    /// <summary>
    /// Unmounts <paramref name="volume"/>.
    /// </summary>
    public Task<IResult> UnmountAsync(VolumeInfo volume);

    /// <summary>
    /// Unmounts <paramref name="volume"/> and ejects or powers off its drive, so that it can be
    /// removed safely.
    /// </summary>
    public Task<IResult> EjectAsync(VolumeInfo volume);
}
