using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Models;

namespace FileSurfer.Core.Services.Shell;

/// <summary>
/// What a context menu was opened on: selected items, or the background of a folder.
/// </summary>
/// <param name="Folder">The open folder.</param>
/// <param name="Paths">The selected items; empty for the folder background.</param>
/// <param name="Extended">Shift was held (Explorer's extended verbs).</param>
public sealed record ShellMenuRequest(string Folder, IReadOnlyList<string> Paths, bool Extended)
{
    /// <summary>
    /// The menu is the folder background's.
    /// </summary>
    public bool IsBackground => Paths.Count == 0;
}

/// <summary>
/// Where a right-click entry comes from, which decides what happens to duplicates.
/// </summary>
public enum ShellMenuOrigin
{
    /// <summary>The system's own: a shell extension or a file manager action file.</summary>
    System,

    /// <summary>Winnux's stand-in for an entry an app adds on Windows but not on Linux.</summary>
    BuiltIn,

    /// <summary>A Windows program installed in Wine.</summary>
    Wine,
}

/// <summary>
/// An entry other programs add to the right-click menu (a shell extension, a file manager
/// action, a Wine program's verb...): a command, or a submenu of entries.
/// </summary>
/// <param name="Title">The label ("Open with Code"); <c>&amp;</c> access keys already removed.</param>
/// <param name="Icon">An icon name from the icon theme or an image path; null for none.</param>
/// <param name="Invoke">Runs the command; null for a submenu.</param>
/// <param name="Children">The submenu's entries; null for a command.</param>
public sealed record ShellMenuItem(
    string Title,
    string? Icon,
    Func<IResult>? Invoke,
    IReadOnlyList<ShellMenuItem>? Children = null
)
{
    /// <summary>
    /// Where the entry comes from.
    /// </summary>
    public ShellMenuOrigin Origin { get; init; } = ShellMenuOrigin.System;

    /// <summary>
    /// For a built-in entry: the labels under which the system may already offer the same thing
    /// ("Open in Code", "Open with VS Code"...); the built-in one is then left out.
    /// </summary>
    public IReadOnlyList<string> Aliases { get; init; } = [];

    /// <summary>
    /// A command entry.
    /// </summary>
    public static ShellMenuItem Command(string title, string? icon, Func<IResult> invoke) => new(title, icon, invoke);

    /// <summary>
    /// A submenu; null when it would be empty.
    /// </summary>
    public static ShellMenuItem? Submenu(string title, string? icon, IReadOnlyList<ShellMenuItem> children) =>
        children.Count == 0 ? null : new(title, icon, null, children);

    /// <summary>
    /// Removes Windows-style access-key markers: "Open w&amp;ith Code" gives "Open with Code",
    /// "&amp;&amp;" a literal "&amp;".
    /// </summary>
    public static string StripAccessKeys(string label) =>
        label.Replace("&&", "\u0001", StringComparison.Ordinal).Replace("&", "", StringComparison.Ordinal).Replace('\u0001', '&');
}

/// <summary>
/// Supplies the right-click entries other programs add.
/// </summary>
public interface IShellMenuProvider
{
    /// <summary>
    /// The entries for <paramref name="request"/>, in menu order. Never throws; a source that
    /// fails contributes nothing.
    /// </summary>
    public Task<IReadOnlyList<ShellMenuItem>> GetItemsAsync(ShellMenuRequest request, CancellationToken ct);
}

/// <summary>
/// Several sources' entries, one after another; a source that fails or is slow doesn't hold
/// back the others' entries beyond <paramref name="timeout"/>.
/// </summary>
public sealed class CompositeShellMenuProvider(IReadOnlyList<IShellMenuProvider> sources, TimeSpan timeout) : IShellMenuProvider
{
    public async Task<IReadOnlyList<ShellMenuItem>> GetItemsAsync(ShellMenuRequest request, CancellationToken ct)
    {
        Task<IReadOnlyList<ShellMenuItem>>[] tasks = sources
            .Select(source => Task.Run(() => source.GetItemsAsync(request, ct), ct))
            .ToArray();
        try
        {
            await Task.WhenAll(tasks).WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Partial results below: what finished in time and without failing.
        }
        return Merge(tasks.Where(t => t.IsCompletedSuccessfully).SelectMany(t => t.Result).ToList());
    }

    /// <summary>
    /// Settles duplicates between sources: a built-in entry the system already offers (by its
    /// title or one of its aliases) is left out, and a Wine entry named like a native one is
    /// marked "(Wine)". Order is kept.
    /// </summary>
    public static IReadOnlyList<ShellMenuItem> Merge(IReadOnlyList<ShellMenuItem> items)
    {
        HashSet<string> system = new(
            items.Where(i => i.Origin == ShellMenuOrigin.System).SelectMany(Titles).Select(Normalize),
            StringComparer.Ordinal
        );
        List<ShellMenuItem> kept = items
            .Where(i => i.Origin != ShellMenuOrigin.BuiltIn || !new[] { i.Title }.Concat(i.Aliases).Any(t => system.Contains(Normalize(t))))
            .ToList();
        HashSet<string> native = new(
            kept.Where(i => i.Origin != ShellMenuOrigin.Wine).Select(i => Normalize(i.Title)),
            StringComparer.Ordinal
        );
        return kept
            .Select(i => i.Origin == ShellMenuOrigin.Wine && native.Contains(Normalize(i.Title)) ? i with { Title = i.Title + " (Wine)" } : i)
            .ToList();
    }

    // A submenu's own title and its entries' (an action may sit in a submenu of its file).
    private static IEnumerable<string> Titles(ShellMenuItem item) =>
        new[] { item.Title }.Concat(item.Children?.SelectMany(Titles) ?? []);

    private static string Normalize(string title) =>
        new string(title.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
}
