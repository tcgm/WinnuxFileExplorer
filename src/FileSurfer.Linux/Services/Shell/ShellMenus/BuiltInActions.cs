using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell.ShellMenus;

/// <summary>
/// Right-click entries that popular apps add on Windows but whose Linux versions don't ("Open
/// with Code", "Git GUI Here", 7-Zip's submenu, VLC's "Play with VLC media player"...), offered
/// when the app is installed. Each is marked <see cref="ShellMenuOrigin.BuiltIn"/> with the
/// labels the system might already use for it, so it is left out when a service menu or action
/// file already provides it.
/// </summary>
public sealed class BuiltInActions(
    Func<DesktopAppDatabase> apps,
    Func<string, IResult> openTerminal,
    Func<string, bool>? onPath = null
) : IActionSource
{
    private readonly Func<string, bool> _onPath = onPath ?? ActionRunner.OnPath;

    /// <summary>
    /// Archive types the extract entries apply to.
    /// </summary>
    public static readonly IReadOnlySet<string> ArchiveExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "7z", "zip", "rar", "tar", "gz", "tgz", "bz2", "tbz2", "xz", "txz", "zst", "tzst", "lz", "lzma", "z",
        "iso", "cab", "arj", "lzh", "wim", "cpio", "rpm", "deb", "dmg", "jar", "apk", "xpi", "001",
    };

    // Editors whose Windows installers add "Open with X" for files, folders and the background.
    private static readonly (string Title, string[] Ids, string[] Aliases)[] Editors =
    [
        ("Open with Code", ["code.desktop", "visual-studio-code.desktop", "com.visualstudio.code.desktop", "code_code.desktop", "code-oss.desktop"],
            ["Open in Code", "Open with VS Code", "Open in VS Code", "Open with Visual Studio Code", "Open in Visual Studio Code", "Open with VSCode", "Open in VSCode"]),
        ("Open with Code - Insiders", ["code-insiders.desktop", "com.visualstudio.code.insiders.desktop", "code-insiders_code-insiders.desktop"], ["Open in Code - Insiders"]),
        ("Open with VSCodium", ["codium.desktop", "com.vscodium.codium.desktop", "codium_codium.desktop", "vscodium.desktop"], ["Open in VSCodium", "Open with Codium", "Open in Codium"]),
        ("Open with Cursor", ["cursor.desktop", "co.anysphere.cursor.desktop"], ["Open in Cursor"]),
        ("Open with Windsurf", ["windsurf.desktop", "com.codeium.windsurf.desktop"], ["Open in Windsurf"]),
        ("Open with Zed", ["dev.zed.Zed.desktop", "zed.desktop"], ["Open in Zed"]),
        ("Open with Sublime Text", ["sublime_text.desktop", "com.sublimetext.three.desktop", "sublime-text_subl.desktop"], ["Open in Sublime Text", "Open with Sublime"]),
    ];

    // JetBrains IDEs: "Open Folder as <IDE> Project" on Windows.
    private static readonly string[] JetBrainsIdes =
        ["IntelliJ IDEA", "PyCharm", "WebStorm", "CLion", "GoLand", "Rider", "PhpStorm", "RubyMine", "RustRover", "DataSpell", "Aqua", "DataGrip", "Android Studio"];

    public IReadOnlyList<ShellMenuItem> Items(ActionContext context)
    {
        DesktopAppDatabase db = apps();
        List<ShellMenuItem> items = new();
        IReadOnlyList<ActionTarget> targets = context.Targets;
        string folder = context.Request.Folder;
        bool background = context.Request.IsBackground;
        bool allFolders = targets.All(t => t.IsDirectory);
        bool allFiles = targets.All(t => !t.IsDirectory);

        // Code editors (Windows: "Open with Code" on files, folders and the folder background).
        foreach ((string title, string[] ids, string[] aliases) in Editors)
            if (ids.Select(db.Find).FirstOrDefault(e => e is { Hidden: false }) is { } editor)
                items.Add(Entry(title, editor.Icon, () => RunEntry(editor, targets, folder), aliases));

        // JetBrains: "Open Folder as IntelliJ IDEA Community Edition Project" (folders).
        if (allFolders)
            foreach (DesktopEntry ide in db.AllApps().Where(IsJetBrainsIde).DistinctBy(e => e.Name))
                if (targets.Count == 1)
                    items.Add(Entry($"Open Folder as {ide.Name} Project", ide.Icon, () => RunEntry(ide, targets, folder), [$"Open in {ide.Name}", $"Open with {ide.Name}"]));

        // Git for Windows: "Git GUI Here" and "Git Bash Here" (folders and the background).
        if (allFolders && targets.Count == 1 && _onPath("git"))
        {
            string dir = targets[0].Path;
            if (GitGui() is { } gitGui)
                items.Add(Entry("Git GUI Here", "git-gui", () => ActionRunner.Start([gitGui], dir), ["Git GUI"]));
            items.Add(Entry("Git Bash Here", "utilities-terminal", () => openTerminal(dir), ["Open Terminal Here", "Open in Terminal", "Open Terminal"]));
        }

        if (!background)
        {
            items.AddRange(Archivers(targets, folder));
            items.AddRange(MediaPlayers(db, targets, folder, allFiles));
            items.AddRange(Compare(targets, allFiles, allFolders));
            items.AddRange(Scanners(targets, folder));
            items.AddRange(Scripting(targets, folder));
        }
        return items;
    }

    private static ShellMenuItem Entry(string title, string? icon, Func<IResult> run, IReadOnlyList<string> aliases) =>
        ShellMenuItem.Command(title, icon, run) with { Origin = ShellMenuOrigin.BuiltIn, Aliases = aliases };

    private static IResult RunEntry(DesktopEntry app, IReadOnlyList<ActionTarget> targets, string folder) =>
        ActionRunner.RunExec(app.Exec, targets, folder, app.Terminal, app.Name, app.Icon, app.FilePath);

    private static bool IsJetBrainsIde(DesktopEntry entry) =>
        JetBrainsIdes.Any(ide => entry.Name.StartsWith(ide, StringComparison.Ordinal))
        && !entry.Name.Contains("Toolbox", StringComparison.OrdinalIgnoreCase)
        && !entry.Id.Contains("toolbox", StringComparison.OrdinalIgnoreCase);

    private string? GitGui() =>
        new[] { "/usr/lib/git-core/git-gui", "/usr/libexec/git-core/git-gui", "/usr/lib/git/git-gui" }.FirstOrDefault(File.Exists)
        ?? (_onPath("git-gui") ? "git-gui" : null);

    // 7-Zip ("7-Zip ▸ Extract Here / Extract to "x/" / Add to "x.7z" / Add to "x.zip" / CRC SHA ▸"),
    // WinRAR ("Extract Here", "Extract to x/", "Add to "x.rar""), PeaZip ("PeaZip ▸ ...").
    private IEnumerable<ShellMenuItem> Archivers(IReadOnlyList<ActionTarget> targets, string folder)
    {
        bool oneArchive = targets.Count == 1 && !targets[0].IsDirectory && ArchiveExtensions.Contains(targets[0].Extension);
        string archiveName = ArchiveBaseName(targets, folder);
        string[] paths = targets.Select(t => t.Path).ToArray();

        if (new[] { "7zz", "7z", "7za" }.FirstOrDefault(_onPath) is { } sevenZip)
        {
            List<ShellMenuItem> menu = new();
            if (oneArchive)
            {
                string archive = targets[0].Path;
                string into = Path.Combine(folder, StemOf(targets[0].Name));
                menu.Add(ShellMenuItem.Command("Extract Here", null, () => ActionRunner.Start([sevenZip, "x", "-aou", "-o" + folder, archive], folder)));
                menu.Add(ShellMenuItem.Command($"Extract to \"{StemOf(targets[0].Name)}/\"", null, () => ActionRunner.Start([sevenZip, "x", "-aou", "-o" + into, archive], folder)));
                menu.Add(ShellMenuItem.Command("Test archive", null, () => InTerminalWithPause([sevenZip, "t", archive], folder)));
            }
            menu.Add(ShellMenuItem.Command($"Add to \"{archiveName}.7z\"", null, () => ActionRunner.Start([sevenZip, "a", Path.Combine(folder, archiveName + ".7z"), .. paths], folder)));
            menu.Add(ShellMenuItem.Command($"Add to \"{archiveName}.zip\"", null, () => ActionRunner.Start([sevenZip, "a", "-tzip", Path.Combine(folder, archiveName + ".zip"), .. paths], folder)));
            if (targets.All(t => !t.IsDirectory))
            {
                List<ShellMenuItem> hashes = new[] { "CRC32", "CRC64", "SHA1", "SHA256", "*" }
                    .Select(h => ShellMenuItem.Command(h == "*" ? "*" : h.Replace("CRC", "CRC-", StringComparison.Ordinal).Replace("SHA", "SHA-", StringComparison.Ordinal),
                        null, () => InTerminalWithPause([sevenZip, "h", "-scrc" + h, .. paths], folder)))
                    .ToList();
                if (ShellMenuItem.Submenu("CRC SHA", null, hashes) is { } crc)
                    yield return crc with { Origin = ShellMenuOrigin.BuiltIn, Aliases = ["CRC SHA"] };
            }
            if (ShellMenuItem.Submenu("7-Zip", "7zip", menu) is { } sub)
                yield return sub with { Origin = ShellMenuOrigin.BuiltIn, Aliases = ["7-Zip", "7Zip"] };
        }

        string? unrar = new[] { "unrar", "rar" }.FirstOrDefault(_onPath);
        if (unrar is not null && targets.Count == 1 && targets[0].Extension == "rar")
        {
            string archive = targets[0].Path;
            string stem = StemOf(targets[0].Name);
            yield return Entry("Extract Here", "package-x-generic", () => ActionRunner.Start([unrar, "x", "-or", archive, folder + "/"], folder), ["Extract Here", "Extract here"]);
            yield return Entry($"Extract to {stem}/", "package-x-generic", () => ActionRunner.Start([unrar, "x", "-or", archive, Path.Combine(folder, stem) + "/"], folder), [$"Extract to {stem}", $"Extract to \"{stem}\""]);
        }
        if (_onPath("rar"))
            yield return Entry($"Add to \"{archiveName}.rar\"", "package-x-generic", () => ActionRunner.Start(["rar", "a", "-ep1", Path.Combine(folder, archiveName + ".rar"), .. paths], folder), []);

        if (new[] { "peazip" }.FirstOrDefault(_onPath) is { } peazip)
        {
            List<ShellMenuItem> menu = new();
            if (oneArchive)
            {
                menu.Add(ShellMenuItem.Command("Extract here", null, () => ActionRunner.Start([peazip, "-ext2here", .. paths], folder)));
                menu.Add(ShellMenuItem.Command("Extract here (smart new folder)", null, () => ActionRunner.Start([peazip, "-ext2folder", .. paths], folder)));
            }
            menu.Add(ShellMenuItem.Command("Add to archive", null, () => ActionRunner.Start([peazip, "-add2archive", .. paths], folder)));
            menu.Add(ShellMenuItem.Command("Add to .7z", null, () => ActionRunner.Start([peazip, "-add27z", .. paths], folder)));
            menu.Add(ShellMenuItem.Command("Add to .zip", null, () => ActionRunner.Start([peazip, "-add2zip", .. paths], folder)));
            if (ShellMenuItem.Submenu("PeaZip", "peazip", menu) is { } sub)
                yield return sub with { Origin = ShellMenuOrigin.BuiltIn, Aliases = ["PeaZip"] };
        }
    }

    // VLC: "Play with VLC media player" and "Add to VLC media player's Playlist" for media
    // files and folders.
    private static IEnumerable<ShellMenuItem> MediaPlayers(DesktopAppDatabase db, IReadOnlyList<ActionTarget> targets, string folder, bool allFiles)
    {
        bool media = targets.All(t => t.IsDirectory || t.Mime.StartsWith("audio/", StringComparison.Ordinal) || t.Mime.StartsWith("video/", StringComparison.Ordinal));
        if (!media || new[] { "vlc.desktop", "org.videolan.VLC.desktop", "vlc_vlc.desktop" }.Select(db.Find).FirstOrDefault(e => e is { Hidden: false }) is not { } vlc)
            yield break;
        // The program part of VLC's Exec (e.g. "flatpak run org.videolan.VLC"), without its codes.
        string[] program = DesktopExec.Tokenize(vlc.Exec).Where(t => !t.StartsWith('%') && t != "--started-from-file").ToArray();
        if (program.Length == 0)
            yield break;
        string[] paths = targets.Select(t => t.Path).ToArray();
        yield return Entry("Play with VLC media player", vlc.Icon, () => ActionRunner.Start([.. program, "--started-from-file", .. paths], folder), ["Play with VLC", "Play in VLC"]);
        yield return Entry("Add to VLC media player's Playlist", vlc.Icon, () => ActionRunner.Start([.. program, "--started-from-file", "--playlist-enqueue", .. paths], folder), ["Enqueue in VLC", "Add to VLC playlist"]);
    }

    // WinMerge / KDiff3 / Beyond Compare on Windows: compare two or three files or folders.
    private IEnumerable<ShellMenuItem> Compare(IReadOnlyList<ActionTarget> targets, bool allFiles, bool allFolders)
    {
        if (targets.Count is not (2 or 3) || !(allFiles || allFolders))
            yield break;
        string[] paths = targets.Select(t => t.Path).ToArray();
        string folder = targets[0].Parent;
        if (_onPath("meld"))
            yield return Entry("Compare with Meld", "org.gnome.Meld", () => ActionRunner.Start(["meld", .. paths], folder), ["Compare", "Meld", "Compare with Meld..."]);
        if (_onPath("kdiff3"))
            yield return Entry("Compare with KDiff3", "kdiff3", () => ActionRunner.Start(["kdiff3", .. paths], folder), ["KDiff3", "Compare"]);
        if (_onPath("bcompare"))
            yield return Entry("Compare with Beyond Compare", "bcompare", () => ActionRunner.Start(["bcompare", .. paths], folder), ["Compare", "Beyond Compare"]);
    }

    // Microsoft Defender's "Scan with Microsoft Defender...": ClamTk, else ClamAV in a terminal.
    private IEnumerable<ShellMenuItem> Scanners(IReadOnlyList<ActionTarget> targets, string folder)
    {
        string[] paths = targets.Select(t => t.Path).ToArray();
        if (_onPath("clamtk"))
            yield return Entry("Scan with ClamTk", "clamtk", () => ActionRunner.Start(["clamtk", .. paths], folder), ["Scan for threats", "Scan with ClamTk..."]);
        else if (_onPath("clamscan"))
            yield return Entry("Scan with ClamAV", "security-medium", () => InTerminalWithPause(["clamscan", "-r", .. paths], folder), ["Scan for threats"]);
    }

    // Python's "Edit with IDLE" and PowerShell's "Run with PowerShell".
    private IEnumerable<ShellMenuItem> Scripting(IReadOnlyList<ActionTarget> targets, string folder)
    {
        if (targets.Count != 1 || targets[0].IsDirectory)
            yield break;
        string path = targets[0].Path;
        if (targets[0].Extension is "py" or "pyw" && new[] { "idle3", "idle", "idle-python3" }.FirstOrDefault(_onPath) is { } idle)
            yield return Entry("Edit with IDLE", "idle", () => ActionRunner.Start([idle, path], folder), ["Edit with IDLE", "Open with IDLE"]);
        if (targets[0].Extension == "ps1" && _onPath("pwsh"))
            yield return Entry("Run with PowerShell", "utilities-terminal", () => InTerminalWithPause(["pwsh", "-NoLogo", "-File", path], folder), []);
    }

    // A command whose output matters (hashes, tests, scans): in a terminal that stays open.
    private static IResult InTerminalWithPause(IReadOnlyList<string> argv, string folder) =>
        ActionRunner.Start(["/bin/sh", "-c", "\"$@\"; printf '\\nPress Enter to close.'; read _", "sh", .. argv], folder, terminal: true);

    /// <summary>
    /// The name 7-Zip and WinRAR give a new archive: the item's name (a file's without its
    /// extension), or the folder's name for several items.
    /// </summary>
    public static string ArchiveBaseName(IReadOnlyList<ActionTarget> targets, string folder) =>
        targets.Count == 1
            ? (targets[0].IsDirectory ? targets[0].Name : StemOf(targets[0].Name))
            : Path.GetFileName(folder.TrimEnd('/')) is { Length: > 0 } name ? name : "Archive";

    // "photos.tar.gz" gives "photos", "notes.txt" gives "notes".
    private static string StemOf(string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        return stem.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) ? stem[..^4] : stem.Length > 0 ? stem : name;
    }
}
