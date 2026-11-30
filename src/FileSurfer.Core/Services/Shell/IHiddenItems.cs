using System.Collections.Generic;
using FileSurfer.Core.Models;

namespace FileSurfer.Core.Services.Shell;

/// <summary>
/// View › Hide selected items: marks items hidden or visible the platform's way (the Hidden
/// attribute on Windows, the folder's <c>.hidden</c> list on Linux).
/// </summary>
public interface IHiddenItems
{
    /// <summary>
    /// Hides (or shows again) <paramref name="paths"/>. Items hidden by their name (a leading
    /// dot) can't be shown this way and are left as they are.
    /// </summary>
    public IResult SetHidden(IReadOnlyList<string> paths, bool hidden);
}
