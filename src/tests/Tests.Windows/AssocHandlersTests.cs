using FileSurfer.Windows.Services.Shell;

namespace Tests.Windows;

/// <summary>
/// The "Open with" apps for a type, as Windows recommends them.
/// </summary>
public class AssocHandlersTests
{
    [Fact]
    public void Text_files_offer_apps_with_names()
    {
        IReadOnlyList<AssocHandlers.Handler> apps = AssocHandlers.For(@"C:\some\notes.txt");

        Assert.NotEmpty(apps); // every Windows has at least Notepad for .txt
        Assert.All(apps, a => Assert.False(string.IsNullOrWhiteSpace(a.Name)));
        Assert.Equal(apps.Count, apps.Select(a => a.Id.ToLowerInvariant()).Distinct().Count());
        Assert.True(apps.Count(a => a.IsDefault) <= 1);
        if (apps.Any(a => a.IsDefault))
            Assert.True(apps[0].IsDefault); // the default comes first
    }

    [Fact]
    public void No_extension_offers_nothing() => Assert.Empty(AssocHandlers.For(@"C:\some\README"));

    // Opens a window, so only with WINNUX_UI_CHECK=1: a temp .txt is opened through Notepad's
    // own handler (as the "Open with" submenu does), and the Notepad it started is closed.
    [Fact]
    public async Task Opening_through_a_handler_starts_that_app()
    {
        if (Environment.GetEnvironmentVariable("WINNUX_UI_CHECK") != "1")
            return;

        string file = Path.Combine(Path.GetTempPath(), $"winnux-openwith-{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, "opened by the Open with test");
        HashSet<int> before = System.Diagnostics.Process.GetProcessesByName("notepad").Select(p => p.Id).ToHashSet();
        try
        {
            AssocHandlers.Handler notepad = AssocHandlers.For(file)
                .First(a => a.Id.EndsWith("notepad.exe", StringComparison.OrdinalIgnoreCase));

            Assert.True(AssocHandlers.Open(file, notepad.Id, out string? error), error);

            System.Diagnostics.Process? started = null;
            for (int i = 0; i < 50 && started is null; i++)
            {
                await Task.Delay(100);
                started = System.Diagnostics.Process.GetProcessesByName("notepad").FirstOrDefault(p => !before.Contains(p.Id));
            }
            Assert.NotNull(started);
            started.Kill();
        }
        finally
        {
            foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName("notepad").Where(p => !before.Contains(p.Id)))
                p.Kill();
            File.Delete(file);
        }
    }
}
