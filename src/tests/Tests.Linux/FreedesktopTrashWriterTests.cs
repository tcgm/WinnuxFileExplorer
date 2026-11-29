using FileSurfer.Core.Models;
using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

/// <summary>
/// Native trashing (freedesktop.org Trash spec). Runs on Linux only; the tests return early
/// elsewhere.
/// </summary>
public sealed class FreedesktopTrashWriterTests : IDisposable
{
    private const int Uid = 1000;
    private static readonly DateTime Now = new(2026, 11, 29, 9, 30, 15);
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-trashw-").FullName;

    private string HomeTrash => Path.Combine(_root, "share", "Trash");

    private string Docs(string name) => Path.Combine(_root, "docs", name);

    public FreedesktopTrashWriterTests() => Directory.CreateDirectory(Path.Combine(_root, "docs"));

    public void Dispose() => Directory.Delete(_root, true);

    private static bool Skip => OperatingSystem.IsWindows();

    [Fact]
    public void Trashing_a_file_writes_files_and_info()
    {
        if (Skip)
            return;
        File.WriteAllText(Docs("My Report.txt"), "data");

        IResult result = FreedesktopTrashWriter.Trash(Docs("My Report.txt"), HomeTrash, Uid, Now);

        Assert.True(result.IsOk, string.Join("; ", result.Errors));
        Assert.False(File.Exists(Docs("My Report.txt")));
        Assert.Equal("data", File.ReadAllText(Path.Combine(HomeTrash, "files", "My Report.txt")));
        string info = File.ReadAllText(Path.Combine(HomeTrash, "info", "My Report.txt.trashinfo"));
        Assert.Equal(
            $"[Trash Info]\nPath={_root.Replace(" ", "%20")}/docs/My%20Report.txt\nDeletionDate=2026-11-29T09:30:15\n",
            info
        );
        // Private directories, as the spec asks.
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.Combine(HomeTrash, "files")));
    }

    [Fact]
    public void Name_clashes_get_a_number_and_restore_finds_the_newest()
    {
        if (Skip)
            return;
        File.WriteAllText(Docs("a.txt"), "first");
        FreedesktopTrashWriter.Trash(Docs("a.txt"), HomeTrash, Uid, Now);
        File.WriteAllText(Docs("a.txt"), "second");
        FreedesktopTrashWriter.Trash(Docs("a.txt"), HomeTrash, Uid, Now.AddMinutes(1));

        Assert.True(File.Exists(Path.Combine(HomeTrash, "files", "a.txt")));
        Assert.True(File.Exists(Path.Combine(HomeTrash, "files", "a.2.txt")));
        Assert.True(File.Exists(Path.Combine(HomeTrash, "info", "a.2.txt.trashinfo")));

        FreedesktopTrash.TrashItem? newest = FreedesktopTrash.FindNewest(Docs("a.txt"), [new FreedesktopTrash.TrashDir(HomeTrash, null)]);
        Assert.NotNull(newest);
        Assert.True(FreedesktopTrash.Restore(newest).IsOk);
        Assert.Equal("second", File.ReadAllText(Docs("a.txt")));
    }

    [Fact]
    public void Folders_and_symlinks_are_trashed_as_they_are()
    {
        if (Skip)
            return;
        Directory.CreateDirectory(Docs("folder/sub"));
        File.WriteAllText(Docs("folder/sub/x.txt"), "x");
        File.WriteAllText(Docs("target.txt"), "t");
        File.CreateSymbolicLink(Docs("link.txt"), Docs("target.txt"));

        Assert.True(FreedesktopTrashWriter.Trash(Docs("folder"), HomeTrash, Uid, Now).IsOk);
        Assert.True(FreedesktopTrashWriter.Trash(Docs("link.txt"), HomeTrash, Uid, Now).IsOk);

        Assert.Equal("x", File.ReadAllText(Path.Combine(HomeTrash, "files", "folder", "sub", "x.txt")));
        Assert.NotNull(new FileInfo(Path.Combine(HomeTrash, "files", "link.txt")).LinkTarget);
        Assert.True(File.Exists(Docs("target.txt"))); // the link's target is untouched
    }

    [Fact]
    public void Dotfiles_keep_their_name_when_numbered()
    {
        if (Skip)
            return;
        File.WriteAllText(Docs(".bashrc"), "1");
        FreedesktopTrashWriter.Trash(Docs(".bashrc"), HomeTrash, Uid, Now);
        File.WriteAllText(Docs(".bashrc"), "2");
        FreedesktopTrashWriter.Trash(Docs(".bashrc"), HomeTrash, Uid, Now);

        Assert.True(File.Exists(Path.Combine(HomeTrash, "files", ".bashrc.2")));
    }

    [Fact]
    public void Refuses_the_trash_itself_and_missing_entries()
    {
        if (Skip)
            return;
        Directory.CreateDirectory(Path.Combine(HomeTrash, "files"));

        Assert.False(FreedesktopTrashWriter.Trash(HomeTrash, HomeTrash, Uid, Now).IsOk);
        Assert.False(FreedesktopTrashWriter.Trash(Path.Combine(HomeTrash, "files"), HomeTrash, Uid, Now).IsOk);
        Assert.False(FreedesktopTrashWriter.Trash(Docs("missing"), HomeTrash, Uid, Now).IsOk);
        Assert.True(Directory.Exists(Path.Combine(HomeTrash, "files")));
    }

    [Fact]
    public void Path_escaping_keeps_slashes()
    {
        Assert.Equal("/home/a/My%20Files/%C3%A9t%C3%A9%20100%25.txt", FreedesktopTrashWriter.EscapePath("/home/a/My Files/été 100%.txt"));
    }

    // /dev/shm is a separate tmpfs in containers and on most desktops: a file there must go to
    // the volume's own trash, with a Path relative to the volume's top directory.
    [Fact]
    public void Other_volumes_use_their_own_trash()
    {
        if (Skip || !Directory.Exists("/dev/shm"))
            return;

        string topDir = "/dev/shm";
        string dir = Path.Combine(topDir, "winnux-test-" + Guid.NewGuid().ToString("N"));
        string uidTrash = Path.Combine(topDir, $".Trash-{Uid}");
        bool trashExisted = Directory.Exists(uidTrash);
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "v.txt"), "v");
            if (FreedesktopTrashWriter.TopDirOf(Path.Combine(dir, "v.txt"), DeviceOf(dir)) != topDir)
                return; // /dev/shm isn't its own mount here

            IResult result = FreedesktopTrashWriter.Trash(Path.Combine(dir, "v.txt"), HomeTrash, Uid, Now);

            Assert.True(result.IsOk, string.Join("; ", result.Errors));
            string info = File.ReadAllText(Path.Combine(uidTrash, "info", "v.txt.trashinfo"));
            Assert.Contains($"Path={Path.GetFileName(dir)}/v.txt\n", info);
            Assert.False(Directory.Exists(Path.Combine(HomeTrash, "files")));

            FreedesktopTrash.TrashItem? item = FreedesktopTrash.FindNewest(
                Path.Combine(dir, "v.txt"),
                FreedesktopTrash.CandidateDirs(Path.Combine(dir, "v.txt"), HomeTrash, Uid)
            );
            Assert.NotNull(item);
            Assert.True(FreedesktopTrash.Restore(item).IsOk);
            Assert.True(File.Exists(Path.Combine(dir, "v.txt")));
        }
        finally
        {
            Directory.Delete(dir, true);
            if (!trashExisted && Directory.Exists(uidTrash))
                Directory.Delete(uidTrash, true);
        }
    }

    private static ulong DeviceOf(string path) =>
        Mono.Unix.Native.Syscall.lstat(path, out Mono.Unix.Native.Stat stat) == 0 ? stat.st_dev : 0;
}
