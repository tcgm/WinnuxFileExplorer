namespace FileSurfer.Core.Services.Shell;

/// <summary>
/// Starting the app at login (with <see cref="BackgroundInstance.BackgroundFlag"/>, no window),
/// so that windows open instantly: the Run key on Windows, an XDG autostart entry on Linux.
/// </summary>
public interface IAutostart
{
    /// <summary>
    /// Starts <paramref name="executablePath"/> in the background at login (replacing an entry
    /// for an older location). Leaves an entry the user turned off in the desktop's startup
    /// settings turned off.
    /// </summary>
    public void Enable(string executablePath);

    /// <summary>
    /// Removes the app's own login entry, if any.
    /// </summary>
    public void Disable();
}
