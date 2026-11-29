using FileSurfer.Core.Models;
using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

/// <summary>
/// Restore reads the freedesktop.org trash layout directly: files/NAME plus info/NAME.trashinfo.
/// </summary>
public sealed class FreedesktopTrashTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-trash-").FullName;
    private string HomeTrash => Path.Combine(_root, "Trash");
    private string Original(string name) => Path.Combine(_root, "docs", name);

    public FreedesktopTrashTests() => Directory.CreateDirectory(Path.Combine(_root, "docs"));

    public void Dispose() => Directory.Delete(_root, true);

    // Writes an entry the way trash-put / Nautilus would.
    private void Trash(string trashName, string originalPath, string content, string deletionDate)
    {
        Directory.CreateDirectory(Path.Combine(HomeTrash, "files"));
        Directory.CreateDirectory(Path.Combine(HomeTrash, "info"));
        File.WriteAllText(Path.Combine(HomeTrash, "files", trashName), content);
        string encoded = string.Join(
            "/",
            originalPath.Split('/').Select(Uri.EscapeDataString)
        );
        File.WriteAllText(
            Path.Combine(HomeTrash, "info", trashName + ".trashinfo"),
            $"[Trash Info]\nPath={encoded}\nDeletionDate={deletionDate}\n"
        );
    }

    private LinuxBinInteraction Bin() => new(new TestShellCommandHandler(), HomeTrash, null);

    [Fact]
    public void Restore_MovesEntryBackAndRemovesInfo()
    {
        string original = Original("My Notes.txt"); // space: Path= is URL-encoded
        Trash("My Notes.txt", original, "hello", "2026-11-28T10:00:00");

        IResult result = Bin().RestoreFile(original);

        Assert.True(result.IsOk, string.Join("; ", result.Errors));
        Assert.Equal("hello", File.ReadAllText(original));
        Assert.Empty(Directory.GetFiles(Path.Combine(HomeTrash, "info")));
        Assert.Empty(Directory.GetFiles(Path.Combine(HomeTrash, "files")));
    }

    [Fact]
    public void Restore_PicksMostRecentlyDeletedCopy()
    {
        string original = Original("a.txt");
        Trash("a.txt", original, "older", "2026-11-28T09:00:00");
        Trash("a.2.txt", original, "newest", "2026-11-28T11:00:00");
        Trash("a.1.txt", original, "middle", "2026-11-28T10:00:00");
        Trash("other.txt", Original("other.txt"), "unrelated", "2026-11-28T12:00:00");

        IResult result = Bin().RestoreFile(original);

        Assert.True(result.IsOk, string.Join("; ", result.Errors));
        Assert.Equal("newest", File.ReadAllText(original));
        Assert.True(File.Exists(Path.Combine(HomeTrash, "files", "a.txt")));
        Assert.True(File.Exists(Path.Combine(HomeTrash, "files", "other.txt")));
    }

    [Fact]
    public void Restore_RefusesToOverwriteExistingFile()
    {
        string original = Original("a.txt");
        Trash("a.txt", original, "trashed", "2026-11-28T10:00:00");
        File.WriteAllText(original, "current");

        IResult result = Bin().RestoreFile(original);

        Assert.False(result.IsOk);
        Assert.Equal("current", File.ReadAllText(original));
        Assert.True(File.Exists(Path.Combine(HomeTrash, "files", "a.txt")));
    }

    [Fact]
    public void Restore_Directory()
    {
        string original = Original("folder");
        Directory.CreateDirectory(Path.Combine(HomeTrash, "files", "folder"));
        File.WriteAllText(Path.Combine(HomeTrash, "files", "folder", "inner.txt"), "x");
        Directory.CreateDirectory(Path.Combine(HomeTrash, "info"));
        File.WriteAllText(
            Path.Combine(HomeTrash, "info", "folder.trashinfo"),
            $"[Trash Info]\nPath={original}\nDeletionDate=2026-11-28T10:00:00\n"
        );

        IResult result = Bin().RestoreDir(original);

        Assert.True(result.IsOk, string.Join("; ", result.Errors));
        Assert.Equal("x", File.ReadAllText(Path.Combine(original, "inner.txt")));
    }

    [Fact]
    public void Restore_NotInTrash_ReturnsError()
    {
        IResult result = Bin().RestoreFile(Original("missing.txt"));

        Assert.False(result.IsOk);
        Assert.Contains("Could not find", result.Errors.First());
    }

    [Fact]
    public void ReadInfo_ResolvesRelativePathAgainstVolumeTopDir()
    {
        string topDir = Path.Combine(_root, "usb");
        string trash = Path.Combine(topDir, ".Trash-1000");
        Directory.CreateDirectory(Path.Combine(trash, "files"));
        Directory.CreateDirectory(Path.Combine(trash, "info"));
        File.WriteAllText(Path.Combine(trash, "files", "pic.png"), "p");
        string info = Path.Combine(trash, "info", "pic.png.trashinfo");
        File.WriteAllText(info, "[Trash Info]\nPath=photos/pic.png\nDeletionDate=2026-11-28T10:00:00\n");

        FreedesktopTrash.TrashItem? item = FreedesktopTrash.ReadInfo(
            info,
            new FreedesktopTrash.TrashDir(trash, topDir)
        );

        Assert.NotNull(item);
        Assert.Equal(Path.Combine(topDir, "photos/pic.png"), item.OriginalPath);
    }

    [Fact]
    public void ListTrash_ReturnsEntriesNewestFirst_AndPurgeRemovesBothFiles()
    {
        Trash("a.txt", Original("a.txt"), "a", "2026-11-28T09:00:00");
        Trash("b.txt", Original("b.txt"), "b", "2026-11-28T11:00:00");
        LinuxBinInteraction bin = Bin();

        IReadOnlyList<FileSurfer.Core.Services.Shell.TrashedItem> items = bin.ListTrash();

        Assert.Equal(["b.txt", "a.txt"], items.Select(i => i.Name));
        Assert.Equal(Original("b.txt"), items[0].OriginalPath);

        Assert.True(bin.PurgeItem(items[0]).IsOk);
        Assert.False(File.Exists(Path.Combine(HomeTrash, "files", "b.txt")));
        Assert.False(File.Exists(Path.Combine(HomeTrash, "info", "b.txt.trashinfo")));
        Assert.Single(bin.ListTrash());
    }

    [Fact]
    public void RestoreItem_PutsListedEntryBack()
    {
        Trash("a.txt", Original("a.txt"), "hello", "2026-11-28T09:00:00");
        LinuxBinInteraction bin = Bin();

        Assert.True(bin.RestoreItem(bin.ListTrash()[0]).IsOk);
        Assert.Equal("hello", File.ReadAllText(Original("a.txt")));
        Assert.Empty(bin.ListTrash());
    }

    [Theory]
    [InlineData(@"/media/user/My\040Disk", "/media/user/My Disk")]
    [InlineData("/plain", "/plain")]
    [InlineData(@"/odd\x", @"/odd\x")]
    public void UnescapeMountField_DecodesOctal(string field, string expected) =>
        Assert.Equal(expected, FreedesktopTrash.UnescapeMountField(field));
}
