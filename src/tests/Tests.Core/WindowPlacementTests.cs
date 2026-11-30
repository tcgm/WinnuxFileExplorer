using System.Text.Json;
using FileSurfer.Core.Models;

namespace Tests.Core;

public class WindowPlacementTests
{
    private static readonly (int, int, int, int)[] TwoScreens = [(0, 0, 1920, 1080), (1920, 0, 1280, 1024)];

    [Fact]
    public void A_window_on_either_screen_is_restored()
    {
        Assert.True(new WindowPlacement { X = 100, Y = 100 }.IsOnScreen(TwoScreens));
        Assert.True(new WindowPlacement { X = 2000, Y = 50 }.IsOnScreen(TwoScreens));
    }

    [Fact]
    public void A_window_from_an_unplugged_monitor_is_not()
    {
        Assert.False(new WindowPlacement { X = 3500, Y = 100 }.IsOnScreen(TwoScreens));
        Assert.False(new WindowPlacement { X = 100, Y = -500 }.IsOnScreen(TwoScreens));
    }

    [Fact]
    public void Tiny_sizes_are_ignored() =>
        Assert.False(new WindowPlacement { Width = 50, Height = 40 }.HasSize);

    [Fact]
    public void Round_trips_through_json()
    {
        WindowPlacement p = new() { X = 10, Y = 20, Width = 1000, Height = 700, Maximized = true, NavigationPane = false, PreviewPane = true };
        Assert.Equal(p, JsonSerializer.Deserialize<WindowPlacement>(JsonSerializer.Serialize(p)));
    }
}
