using FileSurfer.Core;
using Mocks;

namespace Tests.Core.SettingsTests;

public class ThemeMigrationTests
{
    static ThemeMigrationTests() => SettingsRecord.Initialize(new MockDefaultSettingsProvider());

    [Theory]
    [InlineData(true, "Dark")]
    [InlineData(false, "Light")]
    public void Old_settings_keep_their_chosen_look(bool useDarkMode, string expected)
    {
        SettingsRecord settings = new() { useDarkMode = useDarkMode };

        FileSurferSettings.MigrateLegacySettings($$"""{"useDarkMode": {{useDarkMode.ToString().ToLowerInvariant()}}}""", settings);

        Assert.Equal(expected, settings.theme);
    }

    [Fact]
    public void An_explicit_theme_is_left_alone()
    {
        SettingsRecord settings = new() { useDarkMode = true, theme = "System" };

        FileSurferSettings.MigrateLegacySettings("""{"useDarkMode": true, "theme": "System"}""", settings);

        Assert.Equal("System", settings.theme);
    }

    [Fact]
    public void New_installs_follow_the_system() => Assert.Equal("System", new SettingsRecord().theme);
}
