using System;
using System.Text;

namespace FileSurfer.Linux.Services.PackageInstaller;

/// <summary>
/// Writes <c>Exec=</c> values per the Desktop Entry specification, for the .desktop files the
/// package installer creates or patches.
/// </summary>
public static class DesktopEntryWriter
{
    /// <summary>
    /// Quotes a program path for <c>Exec=</c>: inside double quotes, <c>"</c>, <c>`</c>,
    /// <c>$</c> and <c>\</c> get a backslash; then, because the value is also an escaped string,
    /// every backslash is doubled; <c>%</c> is doubled so it isn't read as a field code.
    /// </summary>
    public static string QuoteExecArgument(string argument)
    {
        StringBuilder quoted = new("\"");
        foreach (char c in argument)
        {
            if (c is '"' or '`' or '$' or '\\')
                quoted.Append('\\');
            quoted.Append(c == '%' ? "%%" : c.ToString());
        }
        quoted.Append('"');
        return quoted.ToString().Replace("\\", "\\\\", StringComparison.Ordinal);
    }

    /// <summary>
    /// Points every <c>Exec=</c> line (the main entry and its actions) at
    /// <paramref name="executablePath"/>, keeping the original arguments and field codes
    /// (<c>%U</c>, <c>%F</c>...), and every <c>TryExec=</c> at the same program.
    /// </summary>
    public static string PatchExec(string content, string executablePath)
    {
        StringBuilder result = new();
        string[] lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("Exec=", StringComparison.Ordinal))
                line = "Exec=" + QuoteExecArgument(executablePath) + ArgumentsAfterProgram(trimmed["Exec=".Length..]);
            else if (trimmed.StartsWith("TryExec=", StringComparison.Ordinal))
                line = "TryExec=" + executablePath;

            result.Append(line);
            if (i < lines.Length - 1)
                result.Append('\n');
        }
        return result.ToString();
    }

    /// <summary>
    /// Builds the <c>Exec=</c> value for a generated entry: the program plus <c>%F</c>, so files
    /// can be opened with it.
    /// </summary>
    public static string GeneratedExec(string executablePath) => QuoteExecArgument(executablePath) + " %F";

    // Everything after the first (possibly quoted) token, including its leading space.
    private static string ArgumentsAfterProgram(string value)
    {
        string v = value.TrimStart();
        if (v.Length == 0)
            return string.Empty;

        int end;
        if (v[0] == '"')
        {
            end = 1;
            while (end < v.Length && v[end] != '"')
                end += v[end] == '\\' && end + 1 < v.Length ? 2 : 1;
            end = Math.Min(end + 1, v.Length);
        }
        else
        {
            end = v.IndexOf(' ');
            if (end < 0)
                end = v.Length;
        }
        return v[end..];
    }
}
