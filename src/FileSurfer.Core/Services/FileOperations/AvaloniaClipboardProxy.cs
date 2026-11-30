using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FileSurfer.Core.Models;

namespace FileSurfer.Core.Services.FileOperations;

/// <summary>
/// Provides UI-thread-safe clipboard and storage-provider helpers used by
/// <see cref="ClipboardManager"/> when synchronizing FileSurfer selections with the OS clipboard.
/// </summary>
public class AvaloniaClipboardProxy : IOsClipboardProxy
{
    private static readonly DataTransferItem ClearedMarkItem = DataTransferItem.Create(
        DataFormat.CreateBytesApplicationFormat("filesurfer-clipboard-empty"),
        new byte[] { 1, 2, 3 }
    );

    private readonly Func<TopLevel?> _topLevel;

    /// <summary>
    /// Creates a proxy over the clipboard of whichever window <paramref name="topLevel"/> returns
    /// at the time of each call. Windows come and go, but the clipboard is shared by all of them.
    /// </summary>
    public AvaloniaClipboardProxy(Func<TopLevel?> topLevel) => _topLevel = topLevel;

    private IClipboard CurrentClipboard =>
        _topLevel()?.Clipboard ?? throw new InvalidOperationException("No window is open.");

    private IStorageProvider CurrentStorageProvider =>
        _topLevel()?.StorageProvider ?? throw new InvalidOperationException("No window is open.");

    public Task<IResult> SetTextAsync(string text) =>
        Dispatcher.UIThread.InvokeAsync<IResult>(async () =>
        {
            try
            {
                await CurrentClipboard.SetTextAsync(text);
                return SimpleResult.Ok();
            }
            catch (Exception ex)
            {
                return SimpleResult.Error(ex.Message);
            }
        });

    public Task<Bitmap?> TryGetBitmapAsync() =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            try
            {
                return await CurrentClipboard.TryGetBitmapAsync();
            }
            catch
            {
                return null;
            }
        });

    public Task<string?> TryGetTextAsync() =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            try
            {
                return await CurrentClipboard.TryGetTextAsync();
            }
            catch
            {
                return null;
            }
        });

    private IFileSystemEntry? FromStorageItem(IStorageItem item) =>
        item switch
        {
            IStorageFolder folder => new DirectoryEntry(
                LocalPathTools.NormalizePath(folder.Path.LocalPath),
                LocalPathTools.Instance
            ),
            IStorageFile file => new FileEntry(
                LocalPathTools.NormalizePath(file.Path.LocalPath),
                LocalPathTools.Instance
            ),
            _ => null,
        };

    public Task<IFileSystemEntry[]?> TryGetFilesAsync() =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            try
            {
                IStorageItem[]? files = await CurrentClipboard.TryGetFilesAsync();
                return files?.Select(FromStorageItem).OfType<IFileSystemEntry>().ToArray();
            }
            catch
            {
                return null;
            }
        });

    public Task<IResult> ClearAsync() =>
        Dispatcher.UIThread.InvokeAsync<IResult>(async () =>
        {
            try
            {
                DataTransfer data = new();
                data.Add(ClearedMarkItem);
                await CurrentClipboard.SetDataAsync(data);
                return SimpleResult.Ok();
            }
            catch (Exception ex)
            {
                return SimpleResult.Error(ex.Message);
            }
        });

    private static readonly DataFormat<byte[]> GnomeFormat = DataFormat.CreateBytesPlatformFormat(ClipboardIntent.GnomeFormat);
    private static readonly DataFormat<byte[]> KdeFormat = DataFormat.CreateBytesPlatformFormat(ClipboardIntent.KdeFormat);
    private static readonly DataFormat<byte[]> WindowsFormat = DataFormat.CreateBytesPlatformFormat(ClipboardIntent.WindowsFormat);

    public Task<IResult> CopyToOsClipboardAsync(IFileSystemEntry[] entries, bool cut = false) =>
        Dispatcher.UIThread.InvokeAsync(() => CopyToOsClipboardInternal(entries, cut));

    public Task<bool?> TryGetIsCutAsync() =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            try
            {
                return ClipboardIntent.IsCut(
                    await Value(GnomeFormat),
                    await Value(KdeFormat),
                    await Value(WindowsFormat)
                );
            }
            catch
            {
                return null;
            }
        });

    private async Task<byte[]?> Value(DataFormat<byte[]> format)
    {
        try
        {
            return await CurrentClipboard.TryGetValueAsync(format);
        }
        catch
        {
            return null;
        }
    }

    private async Task<IResult> CopyToOsClipboardInternal(IFileSystemEntry[] entries, bool cut)
    {
        try
        {
            List<Task<IStorageFile?>> fileTasks = new();
            List<Task<IStorageFolder?>> folderTasks = new();
            foreach (IFileSystemEntry entry in entries)
                if (entry is DirectoryEntry)
                    folderTasks.Add(CurrentStorageProvider.TryGetFolderFromPathAsync(entry.PathToEntry));
                else if (entry is FileEntry)
                    fileTasks.Add(CurrentStorageProvider.TryGetFileFromPathAsync(entry.PathToEntry));

            IEnumerable<IStorageItem> files = (await Task.WhenAll(fileTasks))
                .Where(file => file is not null)
                .Cast<IStorageItem>();
            IEnumerable<IStorageItem> folders = (await Task.WhenAll(folderTasks))
                .Where(folder => folder is not null)
                .Cast<IStorageItem>();

            // The files, plus whether they were cut, in the formats other file managers read
            // (so a cut pastes as a move in Nautilus, Dolphin or Explorer).
            DataTransfer data = new();
            foreach (IStorageItem item in files.Concat(folders))
                data.Add(DataTransferItem.CreateFile(item));
            string[] paths = entries.Select(e => e.PathToEntry).ToArray();
            data.Add(DataTransferItem.Create(GnomeFormat, ClipboardIntent.Gnome(paths, cut)));
            data.Add(DataTransferItem.Create(KdeFormat, ClipboardIntent.Kde(cut)));
            data.Add(DataTransferItem.Create(WindowsFormat, ClipboardIntent.Windows(cut)));
            await CurrentClipboard.SetDataAsync(data);
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            _ = await ClearAsync();
            return SimpleResult.Error(ex.Message);
        }
    }
}
