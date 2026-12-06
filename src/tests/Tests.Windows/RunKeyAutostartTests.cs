using FileSurfer.Windows.Services.Shell;
using Microsoft.Win32;

namespace Tests.Windows;

/// <summary>
/// The sign-in entry that starts the background copy, written under a throwaway key (never the
/// real Run key).
/// </summary>
public sealed class RunKeyAutostartTests : IDisposable
{
    private readonly string _keyPath = $@"Software\WinnuxTests\Run-{Guid.NewGuid():N}";

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(@"Software\WinnuxTests", throwOnMissingSubKey: false);

    [Fact]
    public void Enable_writes_the_background_command_and_Disable_removes_it()
    {
        RunKeyAutostart autostart = new(_keyPath);

        autostart.Enable(@"C:\Apps\Winnux Explorer\FileSurfer.Windows.exe");

        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(_keyPath)!)
            Assert.Equal(@"""C:\Apps\Winnux Explorer\FileSurfer.Windows.exe"" --background", key.GetValue(RunKeyAutostart.ValueName));

        autostart.Disable();
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(_keyPath)!)
            Assert.Null(key.GetValue(RunKeyAutostart.ValueName));
        autostart.Disable(); // nothing to remove: no error
    }
}
