using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;
using Tmds.DBus.Protocol;

namespace FileSurfer.Linux.Services.Shell;

/// <summary>
/// <see cref="IVolumeManager"/> backed by udisks2 on the system D-Bus: the same service GNOME
/// Files and Dolphin use, so mounting and ejecting get the usual polkit prompts.
/// </summary>
public sealed class UDisks2VolumeManager : IVolumeManager
{
    private const string Service = "org.freedesktop.UDisks2";
    private const string RootPath = "/org/freedesktop/UDisks2";
    private const string ObjectManagerInterface = "org.freedesktop.DBus.ObjectManager";
    private const string PropertiesInterface = "org.freedesktop.DBus.Properties";

    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly List<IDisposable> _subscriptions = [];
    private Connection? _connection;
    private bool _unavailable;

    public event Action? VolumesChanged;

    private async Task<Connection?> GetConnectionAsync()
    {
        if (_connection is not null || _unavailable)
            return _connection;

        await _connectLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_connection is not null || _unavailable)
                return _connection;

            if (Address.System is not { } address)
            {
                _unavailable = true;
                return null;
            }

            Connection connection = new(address);
            await connection.ConnectAsync().ConfigureAwait(false);
            await SubscribeAsync(connection).ConfigureAwait(false);
            _connection = connection;
            return connection;
        }
        catch (Exception)
        {
            // No system bus (some containers), or a sandbox without access to udisks2.
            _unavailable = true;
            return null;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    // Hotplug and mount changes: objects appearing/disappearing, and property changes such as
    // Filesystem.MountPoints.
    private async Task SubscribeAsync(Connection connection)
    {
        foreach (MatchRule rule in new[]
        {
            new MatchRule { Type = MessageType.Signal, Sender = Service, Interface = ObjectManagerInterface, Member = "InterfacesAdded" },
            new MatchRule { Type = MessageType.Signal, Sender = Service, Interface = ObjectManagerInterface, Member = "InterfacesRemoved" },
            new MatchRule { Type = MessageType.Signal, Sender = Service, Interface = PropertiesInterface, Member = "PropertiesChanged", PathNamespace = RootPath },
        })
        {
            IDisposable subscription = await connection
                .AddMatchAsync<object?>(
                    rule,
                    static (_, _) => null,
                    (exception, _, _, state) =>
                    {
                        if (exception is null)
                            ((UDisks2VolumeManager)state!).VolumesChanged?.Invoke();
                    },
                    readerState: null,
                    handlerState: this,
                    emitOnCapturedContext: false
                )
                .ConfigureAwait(false);
            _subscriptions.Add(subscription);
        }
    }

    public async Task<IReadOnlyList<VolumeInfo>?> GetVolumesAsync()
    {
        if (await GetConnectionAsync().ConfigureAwait(false) is not { } connection)
            return null;

        try
        {
            MessageBuffer message = CreateCall(connection, RootPath, ObjectManagerInterface, "GetManagedObjects");
            Dictionary<string, Dictionary<string, UDisks2Volumes.Properties>> objects =
                await connection
                    .CallMethodAsync(message, static (m, _) => ReadManagedObjects(m), null)
                    .ConfigureAwait(false);
            return UDisks2Volumes.Select(objects);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<ValueResult<string>> MountAsync(VolumeInfo volume)
    {
        if (await GetConnectionAsync().ConfigureAwait(false) is not { } connection)
            return ValueResult<string>.Error("The udisks2 service is not available.");

        try
        {
            MessageBuffer message = CreateCall(connection, volume.Id, UDisks2Volumes.FilesystemInterface, "Mount", withOptions: true);
            string mountPoint = await connection
                .CallMethodAsync(message, static (m, _) => m.GetBodyReader().ReadString(), null)
                .ConfigureAwait(false);
            return ValueResult<string>.Ok(mountPoint);
        }
        catch (DBusException ex)
        {
            return ValueResult<string>.Error(ex.ErrorMessage ?? ex.Message);
        }
        catch (Exception ex)
        {
            return ValueResult<string>.Error(ex.Message);
        }
    }

    public Task<IResult> UnmountAsync(VolumeInfo volume) =>
        CallVoidAsync(volume.Id, UDisks2Volumes.FilesystemInterface, "Unmount");

    public async Task<IResult> EjectAsync(VolumeInfo volume)
    {
        if (volume.IsMounted)
        {
            IResult unmounted = await UnmountAsync(volume).ConfigureAwait(false);
            if (!unmounted.IsOk)
                return unmounted;
        }

        if (await GetDriveAsync(volume) is not { } drive)
            return SimpleResult.Ok(); // nothing more to do: unmounted is safe to remove

        // Discs and card readers eject; USB sticks and disks are powered off.
        if (drive.Properties.Bool("Ejectable"))
            return await CallVoidAsync(drive.Path, UDisks2Volumes.DriveInterface, "Eject").ConfigureAwait(false);
        if (drive.Properties.Bool("CanPowerOff"))
            return await CallVoidAsync(drive.Path, UDisks2Volumes.DriveInterface, "PowerOff").ConfigureAwait(false);

        return SimpleResult.Ok();
    }

    private async Task<(string Path, UDisks2Volumes.Properties Properties)?> GetDriveAsync(VolumeInfo volume)
    {
        if (await GetConnectionAsync().ConfigureAwait(false) is not { } connection)
            return null;

        try
        {
            MessageBuffer message = CreateCall(connection, RootPath, ObjectManagerInterface, "GetManagedObjects");
            var objects = await connection
                .CallMethodAsync(message, static (m, _) => ReadManagedObjects(m), null)
                .ConfigureAwait(false);

            if (
                !objects.TryGetValue(volume.Id, out var blockObject)
                || !blockObject.TryGetValue(UDisks2Volumes.BlockInterface, out var block)
            )
                return null;

            string drivePath = block.String("Drive");
            return objects.TryGetValue(drivePath, out var driveObject)
                && driveObject.TryGetValue(UDisks2Volumes.DriveInterface, out var drive)
                ? (drivePath, drive)
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task<IResult> CallVoidAsync(string path, string @interface, string member)
    {
        if (await GetConnectionAsync().ConfigureAwait(false) is not { } connection)
            return SimpleResult.Error("The udisks2 service is not available.");

        try
        {
            await connection.CallMethodAsync(CreateCall(connection, path, @interface, member, withOptions: true)).ConfigureAwait(false);
            return SimpleResult.Ok();
        }
        catch (DBusException ex)
        {
            return SimpleResult.Error(ex.ErrorMessage ?? ex.Message);
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }

    // udisks2 methods take an a{sv} options dictionary; an empty one gives the defaults (and
    // allows the polkit authentication prompt).
    private static MessageBuffer CreateCall(
        Connection connection,
        string path,
        string @interface,
        string member,
        bool withOptions = false
    )
    {
        using MessageWriter writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: Service,
            path: path,
            @interface: @interface,
            member: member,
            signature: withOptions ? "a{sv}" : null
        );
        if (withOptions)
            writer.WriteDictionary(new Dictionary<string, VariantValue>());

        return writer.CreateMessage();
    }

    // Reply signature: a{oa{sa{sv}}}
    private static Dictionary<string, Dictionary<string, UDisks2Volumes.Properties>> ReadManagedObjects(Message message)
    {
        Reader reader = message.GetBodyReader();
        Dictionary<string, Dictionary<string, UDisks2Volumes.Properties>> objects = new();

        ArrayEnd objectsEnd = reader.ReadDictionaryStart();
        while (reader.HasNext(objectsEnd))
        {
            string path = reader.ReadObjectPathAsString();
            Dictionary<string, UDisks2Volumes.Properties> interfaces = new();

            ArrayEnd interfacesEnd = reader.ReadDictionaryStart();
            while (reader.HasNext(interfacesEnd))
            {
                string name = reader.ReadString();
                Dictionary<string, VariantValue> raw = reader.ReadDictionaryOfStringToVariantValue();
                interfaces[name] = new UDisks2Volumes.Properties(
                    raw.ToDictionary(kv => kv.Key, kv => ToPlain(kv.Value))
                );
            }
            objects[path] = interfaces;
        }
        return objects;
    }

    private static object? ToPlain(VariantValue value)
    {
        try
        {
            return value.Type switch
            {
                VariantValueType.Variant => ToPlain(value.GetVariantValue()),
                VariantValueType.String => value.GetString(),
                VariantValueType.ObjectPath => value.GetObjectPathAsString(),
                VariantValueType.Bool => value.GetBool(),
                VariantValueType.UInt64 => value.GetUInt64(),
                VariantValueType.UInt32 => (ulong)value.GetUInt32(),
                VariantValueType.Int32 => value.GetInt32(),
                VariantValueType.Array when value.ItemType == VariantValueType.Byte => value.GetArray<byte>(),
                VariantValueType.Array when value.ItemType == VariantValueType.Array =>
                    Enumerable.Range(0, value.Count).Select(i => ToPlain(value.GetItem(i))).OfType<byte[]>().ToList(),
                VariantValueType.Array when value.ItemType == VariantValueType.String => value.GetArray<string>(),
                _ => null,
            };
        }
        catch (Exception)
        {
            return null; // a property shape we don't use
        }
    }

    public void Dispose()
    {
        foreach (IDisposable subscription in _subscriptions)
            subscription.Dispose();
        _subscriptions.Clear();
        _connection?.Dispose();
        _connection = null;
    }
}
