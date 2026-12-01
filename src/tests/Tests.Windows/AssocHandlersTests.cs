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
}
