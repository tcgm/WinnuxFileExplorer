using System;

namespace FileSurfer.Core.Models;

/// <summary>
/// The nine rwx permission bits of a Unix file (owner, group, others), as shown and edited on the
/// Permissions tab. Special bits (setuid, setgid, sticky) are not part of this value and are
/// preserved by <see cref="ApplyTo"/>.
/// </summary>
public readonly record struct UnixPermissions(int Bits)
{
    /// <summary>
    /// The mask of the nine rwx bits (0777).
    /// </summary>
    public const int RwxMask = 0b111_111_111;

    /// <summary>
    /// Parses an <c>rwxr-x---</c> string (exactly nine characters; any letter means set).
    /// </summary>
    public static UnixPermissions Parse(string rwx)
    {
        if (rwx.Length != 9)
            throw new FormatException($"\"{rwx}\" is not a 9-character permission string.");

        int bits = 0;
        for (int i = 0; i < 9; i++)
            if (rwx[i] != '-')
                bits |= 1 << (8 - i);
        return new UnixPermissions(bits);
    }

    /// <summary>
    /// Gets whether the bit for <paramref name="who"/> (0 owner, 1 group, 2 others) and
    /// <paramref name="what"/> (0 read, 1 write, 2 execute) is set.
    /// </summary>
    public bool Has(int who, int what) => (Bits & Bit(who, what)) != 0;

    /// <summary>
    /// Returns a copy with that bit set or cleared.
    /// </summary>
    public UnixPermissions With(int who, int what, bool value) =>
        new(value ? Bits | Bit(who, what) : Bits & ~Bit(who, what));

    /// <summary>
    /// Replaces the rwx bits of a full <paramref name="mode"/>, keeping its other bits.
    /// </summary>
    public int ApplyTo(int mode) => (mode & ~RwxMask) | (Bits & RwxMask);

    private const int AnyExecute = 0b001_001_001;

    /// <summary>
    /// The mode an item inside a folder gets when these permissions are applied to the folder's
    /// contents ("smart X", like chmod's <c>X</c>): read and write as chosen; execute as chosen
    /// for folders, but for files only if the file was already executable by someone, so data
    /// files don't become programs.
    /// </summary>
    public int ApplyToContent(int mode, bool isDirectory)
    {
        int result = ApplyTo(mode);
        if (!isDirectory && (mode & AnyExecute) == 0)
            result &= ~AnyExecute;
        return result;
    }

    /// <summary>
    /// Gets the octal form ("755").
    /// </summary>
    public string Octal => Convert.ToString(Bits & RwxMask, 8).PadLeft(3, '0');

    public override string ToString()
    {
        Span<char> chars = stackalloc char[9];
        const string letters = "rwx";
        for (int i = 0; i < 9; i++)
            chars[i] = (Bits & (1 << (8 - i))) != 0 ? letters[i % 3] : '-';
        return new string(chars);
    }

    private static int Bit(int who, int what) => 1 << (8 - (who * 3 + what));
}
