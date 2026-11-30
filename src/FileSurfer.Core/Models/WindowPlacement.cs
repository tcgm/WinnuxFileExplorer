using System.Collections.Generic;
using System.Linq;

namespace FileSurfer.Core.Models;

/// <summary>
/// Where the last closed window was and which panes it showed, so the next window opens the
/// same way, as Explorer remembers.
/// </summary>
public sealed record WindowPlacement
{
    public int X { get; init; }
    public int Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public bool Maximized { get; init; }
    public bool NavigationPane { get; init; } = true;
    public bool PreviewPane { get; init; }
    public bool DetailsPane { get; init; }

    /// <summary>
    /// The smallest size worth restoring.
    /// </summary>
    public const double MinWidth = 400, MinHeight = 300;

    /// <summary>
    /// Gets whether the window's title bar would land on one of <paramref name="screens"/>
    /// (x, y, width, height in pixels), so a placement from an unplugged monitor isn't restored
    /// off screen.
    /// </summary>
    public bool IsOnScreen(IEnumerable<(int X, int Y, int Width, int Height)> screens) =>
        screens.Any(s => X + 40 >= s.X && X + 40 < s.X + s.Width && Y + 10 >= s.Y && Y + 10 < s.Y + s.Height);

    /// <summary>
    /// Gets whether the size is usable.
    /// </summary>
    public bool HasSize => Width >= MinWidth && Height >= MinHeight;
}
