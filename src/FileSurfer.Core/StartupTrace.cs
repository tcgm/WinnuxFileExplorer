using System;
using System.Diagnostics;

namespace FileSurfer.Core;

/// <summary>
/// Opt-in startup timing (<c>WINNUX_STARTUP_TRACE=1</c>): prints each startup stage with the
/// milliseconds since the process started, to find what delays the first window.
/// </summary>
public static class StartupTrace
{
    private static readonly bool Enabled = Environment.GetEnvironmentVariable("WINNUX_STARTUP_TRACE") == "1";
    private static readonly DateTime ProcessStart = Enabled ? Process.GetCurrentProcess().StartTime.ToUniversalTime() : default;
    private static bool _firstListingDone;

    public static void Mark(string stage)
    {
        if (Enabled)
            Console.Error.WriteLine($"[startup] {(DateTime.UtcNow - ProcessStart).TotalMilliseconds,7:0} ms  {stage}");
    }

    /// <summary>
    /// Marks the first folder listing shown, once.
    /// </summary>
    public static void MarkFirstListing()
    {
        if (!Enabled || _firstListingDone)
            return;
        _firstListingDone = true;
        Mark("first folder listing shown");
    }
}
