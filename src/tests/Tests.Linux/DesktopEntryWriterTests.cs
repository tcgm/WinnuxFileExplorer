using FileSurfer.Linux.Services.PackageInstaller;
using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

public class DesktopEntryWriterTests
{
    private static IReadOnlyList<string> Launch(string content, string file)
    {
        DesktopEntry entry = DesktopEntry.Parse("app.desktop", "/tmp/app.desktop", content)!;
        return DesktopExec.Expand(entry, file);
    }

    [Theory]
    [InlineData("/opt/My Apps/app")]
    [InlineData("/home/a/\"quoted\" $HOME `cmd`/app")]
    [InlineData(@"/home/a/back\slash/100%/app")]
    public void Generated_entries_launch_the_exact_program_with_the_file(string exe)
    {
        string content = $"[Desktop Entry]\nType=Application\nName=App\nExec={DesktopEntryWriter.GeneratedExec(exe)}\n";

        Assert.Equal([exe, "/tmp/doc.txt"], Launch(content, "/tmp/doc.txt"));
    }

    [Fact]
    public void Patching_keeps_arguments_and_field_codes()
    {
        const string bundled = "[Desktop Entry]\nName=Editor\nTryExec=editor\nExec=editor --new-window %U\n\n[Desktop Action New]\nExec=\"old path/editor\" --new\n";

        string patched = DesktopEntryWriter.PatchExec(bundled, "/opt/Editor App/bin/editor");

        Assert.Contains("Exec=\"/opt/Editor App/bin/editor\" --new-window %U\n", patched);
        Assert.Contains("Exec=\"/opt/Editor App/bin/editor\" --new\n", patched);
        Assert.Contains("TryExec=/opt/Editor App/bin/editor\n", patched);
        Assert.Equal(["/opt/Editor App/bin/editor", "--new-window", "file:///tmp/a.txt"], Launch(patched, "/tmp/a.txt"));
    }

    [Fact]
    public void An_exec_without_arguments_stays_without() =>
        Assert.Equal("[Desktop Entry]\nExec=\"/opt/x\"", DesktopEntryWriter.PatchExec("[Desktop Entry]\nExec=x", "/opt/x"));
}
