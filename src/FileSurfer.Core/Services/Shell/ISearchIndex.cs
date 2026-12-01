using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FileSurfer.Core.Services.Shell;

/// <summary>
/// The system's file index (Windows Search; plocate / locate on Linux), used so search results
/// appear at once, as in Explorer. The folder crawl still runs afterwards and adds anything the
/// index doesn't know yet, so a stale index never hides results.
/// </summary>
public interface ISearchIndex
{
    /// <summary>
    /// Gets the index's name, for diagnostics.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Finds the indexed files and folders under <paramref name="root"/> (only its own entries
    /// unless <paramref name="recursive"/>) whose names contain every one of
    /// <paramref name="words"/>, ignoring case. Returns null when the index can't answer (not
    /// running, root not indexed), in which case only the crawl is used.
    /// </summary>
    public Task<IReadOnlyList<string>?> FindAsync(
        IReadOnlyList<string> words,
        string root,
        bool recursive,
        CancellationToken ct
    );
}
