using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Windows.Services.Shell;

/// <summary>
/// Windows' own Optimize Drives (dfrgui), Disk Cleanup (cleanmgr) and Format dialog
/// (SHFormatDrive).
/// </summary>
public sealed class WindowsDriveTools : IDriveTools
{
    private const uint FormatIdDefault = 0xFFFF;
    private const uint FormatError = 0xFFFFFFFF;
    private const uint FormatCancelled = 0xFFFFFFFE;
    private const uint FormatNoFormat = 0xFFFFFFFD;

    [DllImport("shell32.dll")]
    private static extern uint SHFormatDrive(nint hwnd, uint drive, uint fmtId, uint options);

    private static string System32(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    public bool CanOptimize => File.Exists(System32("dfrgui.exe"));

    public bool CanCleanup => File.Exists(System32("cleanmgr.exe"));

    public bool CanFormat => true;

    public IResult Optimize(string drive, nint owner) => Start(System32("dfrgui.exe"));

    public IResult Cleanup(string drive, nint owner) =>
        DriveLetter(drive) is { } letter
            ? Start(System32("cleanmgr.exe"), "/d", letter.ToString())
            : SimpleResult.Error("Disk Cleanup works on drives with a letter.");

    public IResult Format(string drive, nint owner)
    {
        if (DriveLetter(drive) is not { } letter)
            return SimpleResult.Error("Only drives with a letter can be formatted.");
        uint result = SHFormatDrive(owner, (uint)(letter - 'A'), FormatIdDefault, 0);
        return result switch
        {
            FormatError => SimpleResult.Error($"Windows was unable to complete the format of {letter}:."),
            FormatNoFormat => SimpleResult.Error($"{letter}: can't be formatted."),
            _ => SimpleResult.Ok(), // done, or FormatCancelled
        };
    }

    private static char? DriveLetter(string drive) =>
        drive.Length >= 2 && drive[1] == ':' && char.IsAsciiLetter(drive[0]) ? char.ToUpperInvariant(drive[0]) : null;

    private static IResult Start(string exe, params string[] args)
    {
        try
        {
            ProcessStartInfo psi = new(exe) { UseShellExecute = false };
            foreach (string arg in args)
                psi.ArgumentList.Add(arg);
            Process.Start(psi)?.Dispose();
            return SimpleResult.Ok();
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
    }
}
