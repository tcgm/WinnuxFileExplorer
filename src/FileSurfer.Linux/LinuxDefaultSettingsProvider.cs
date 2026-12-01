using System;
using System.IO;
using System.Linq;
using FileSurfer.Core;

namespace FileSurfer.Linux;

/// <summary>
/// Resolves Linux defaults for terminal and text editor settings.
/// </summary>
public class LinuxDefaultSettingsProvider : IDefaultSettingsProvider
{
    private static readonly string[] CommonGuiTextEditors =
    {
        "gedit",
        "pluma",
        "mousepad",
        "kwrite",
        "kate",
        "codium",
        "vscodium",
        "code",
        "atom",
        "subl",
        "notepadqq",
        "geany",
        "micro",
    };

    private (string Executable, string TerminalArgs)? _terminal;
    private string? _textEditor;


    private (string Executable, string TerminalArgs) GetTerminal()
    {
        if (_terminal is not null)
            return _terminal.Value;

        _terminal = TerminalDetection.Choose(
            IsOnPath,
            Variable("TERMINAL"),
            Variable("XDG_CURRENT_DESKTOP")
        );
        return _terminal.Value;
    }

    private string GetTextEditor(string? editorFromVar)
    {
        if (_textEditor is not null)
            return _textEditor;

        if (
            editorFromVar is not null
            && CommonGuiTextEditors.Contains(editorFromVar, StringComparer.OrdinalIgnoreCase)
        )
            return _textEditor = editorFromVar;

        foreach (string textEditor in CommonGuiTextEditors)
            if (IsOnPath(textEditor))
                return _textEditor = textEditor;

        return _textEditor = string.Empty;
    }

    /// <summary>
    /// Whether <paramref name="program"/> is an executable file in a <c>PATH</c> directory (what
    /// <c>which</c> answers). Checked in-process: this runs at every startup, and starting a
    /// <c>which</c> process per candidate cost about a tenth of a second.
    /// </summary>
    public static bool IsOnPath(string program) => IsOnPath(program, Environment.GetEnvironmentVariable("PATH"));

    public static bool IsOnPath(string program, string? path)
    {
        if (string.IsNullOrWhiteSpace(program) || string.IsNullOrEmpty(path))
            return false;
        if (program.Contains('/'))
            return IsExecutableFile(program);

        foreach (string dir in path.Split(':', StringSplitOptions.RemoveEmptyEntries))
            if (IsExecutableFile(Path.Combine(dir, program)))
                return true;
        return false;
    }

    private static bool IsExecutableFile(string file)
    {
        try
        {
            if (!File.Exists(file))
                return false;
            if (OperatingSystem.IsWindows())
                return true;
            UnixFileMode mode = File.GetUnixFileMode(file);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? Variable(string varName)
    {
        string? result = Environment.GetEnvironmentVariable(varName);
        return string.IsNullOrWhiteSpace(result) ? null : result;
    }

    public void PopulateDefaults(SettingsRecord settingsRecord)
    {
        (string terminal, string terminalArgs) = GetTerminal();
        string textEditor = GetTextEditor(Variable("EDITOR"));

        settingsRecord.newDirectoryName = "New Directory";
        settingsRecord.notepadApp = textEditor;
        settingsRecord.notepadAppArgs = string.Empty;
        settingsRecord.terminal = terminal;
        settingsRecord.terminalArgs = terminalArgs;
    }
}
