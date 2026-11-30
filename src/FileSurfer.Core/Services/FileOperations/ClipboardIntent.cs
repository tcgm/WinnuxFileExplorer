using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FileSurfer.Core.Services.FileOperations;

/// <summary>
/// How file managers tell each other whether files on the clipboard were cut or copied:
/// <c>x-special/gnome-copied-files</c> (GNOME, Xfce, Cinnamon, MATE...: "cut" or "copy", then
/// one URI per line), <c>application/x-kde-cutselection</c> (KDE: "1" for cut) and Windows'
/// <c>Preferred DropEffect</c> (a DWORD: 2 = move, 5 = copy + link).
/// </summary>
public static class ClipboardIntent
{
    public const string GnomeFormat = "x-special/gnome-copied-files";
    public const string KdeFormat = "application/x-kde-cutselection";
    public const string WindowsFormat = "Preferred DropEffect";

    private const int DropEffectCopy = 1;
    private const int DropEffectMove = 2;
    private const int DropEffectLink = 4;

    /// <summary>
    /// The <c>x-special/gnome-copied-files</c> payload for <paramref name="paths"/>.
    /// </summary>
    public static byte[] Gnome(IEnumerable<string> paths, bool cut) =>
        Encoding.UTF8.GetBytes(
            string.Join('\n', [cut ? "cut" : "copy", .. paths.Select(p => new Uri(p).AbsoluteUri)])
        );

    public static byte[] Kde(bool cut) => Encoding.ASCII.GetBytes(cut ? "1" : "0");

    public static byte[] Windows(bool cut) =>
        BitConverter.GetBytes(cut ? DropEffectMove : DropEffectCopy | DropEffectLink);

    /// <summary>
    /// Reads whichever of the three formats is present: true for cut, false for copy, null when
    /// none says.
    /// </summary>
    public static bool? IsCut(byte[]? gnome, byte[]? kde, byte[]? windows)
    {
        if (gnome is { Length: > 0 })
        {
            string first = Encoding.UTF8.GetString(gnome).Split('\n', 2)[0].Trim().TrimEnd('\0');
            if (first is "cut")
                return true;
            if (first is "copy")
                return false;
        }
        if (kde is { Length: > 0 })
            return Encoding.ASCII.GetString(kde).TrimEnd('\0').Trim() == "1";
        if (windows is { Length: >= 4 })
        {
            int effect = BitConverter.ToInt32(windows, 0);
            return (effect & DropEffectMove) != 0 && (effect & DropEffectCopy) == 0;
        }
        return null;
    }
}
