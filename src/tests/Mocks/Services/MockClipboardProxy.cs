using Avalonia.Media.Imaging;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.FileOperations;

namespace Mocks.Services;

public class MockClipboardProxy : ServiceMock, IOsClipboardProxy
{
    /// <summary>Files another app put on the clipboard.</summary>
    public IFileSystemEntry[]? OsFiles { get; set; }

    /// <summary>Whether that app says they were cut.</summary>
    public bool? OsIsCut { get; set; }

    /// <summary>The cut flag of the last <see cref="CopyToOsClipboardAsync"/>.</summary>
    public bool? LastCut { get; private set; }

    public virtual Task<bool?> TryGetIsCutAsync() => Task.FromResult(OsIsCut);

    public virtual Task<IResult> SetTextAsync(string text)
    {
        RecordCall(nameof(SetTextAsync), text);
        return Task.FromResult<IResult>(SimpleResult.Ok());
    }

    public virtual Task<Bitmap?> TryGetBitmapAsync()
    {
        RecordCall(nameof(TryGetBitmapAsync));
        return Task.FromResult<Bitmap?>(null);
    }

    public virtual Task<string?> TryGetTextAsync()
    {
        RecordCall(nameof(TryGetTextAsync));
        return Task.FromResult<string?>(null);
    }

    public virtual Task<IFileSystemEntry[]?> TryGetFilesAsync()
    {
        RecordCall(nameof(TryGetFilesAsync));
        return Task.FromResult(OsFiles);
    }

    public virtual Task<IResult> ClearAsync()
    {
        RecordCall(nameof(ClearAsync));
        return Task.FromResult<IResult>(SimpleResult.Ok());
    }

    public virtual Task<IResult> CopyToOsClipboardAsync(IFileSystemEntry[] entries, bool cut = false)
    {
        RecordCall(nameof(CopyToOsClipboardAsync), (object)entries);
        LastCut = cut;
        return Task.FromResult<IResult>(SimpleResult.Ok());
    }
}
