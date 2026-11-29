using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using FileSurfer.Core.Services.FileOperations;
using Microsoft.Win32;

namespace FileSurfer.Windows.Services.FileOperations;

/// <summary>
/// Explorer's New menu entries from the registry: <c>HKCR\.ext\ShellNew</c> (or
/// <c>HKCR\.ext\ProgID\ShellNew</c>) with <c>NullFile</c>, <c>FileName</c> or <c>Data</c>.
/// Entries that run a <c>Command</c> (e.g. the shortcut wizard) are not offered.
/// </summary>
public sealed class ShellNewTemplates : ITemplateProvider
{
    private readonly Lazy<IReadOnlyList<FileTemplate>> _templates = new(Load);

    public IReadOnlyList<FileTemplate> GetTemplates() => _templates.Value;

    private static IReadOnlyList<FileTemplate> Load()
    {
        List<FileTemplate> templates = new();
        try
        {
            foreach (string ext in Registry.ClassesRoot.GetSubKeyNames().Where(n => n.StartsWith('.')))
                if (TryRead(ext) is { } template)
                    templates.Add(template);
        }
        catch (Exception)
        {
            // Registry not readable: no templates.
        }
        templates.Sort((a, b) => string.Compare(a.MenuText, b.MenuText, StringComparison.CurrentCultureIgnoreCase));
        return templates;
    }

    private static FileTemplate? TryRead(string ext)
    {
        using RegistryKey? extKey = Registry.ClassesRoot.OpenSubKey(ext);
        if (extKey is null)
            return null;

        string? progId = extKey.GetValue(string.Empty) as string;
        using RegistryKey? shellNew =
            extKey.OpenSubKey("ShellNew")
            ?? (string.IsNullOrEmpty(progId) ? null : extKey.OpenSubKey(Path.Combine(progId, "ShellNew")));
        // Command/Handler entries need a wizard or shell extension (e.g. New > Shortcut); libraries
        // only belong in the Libraries folder.
        if (
            shellNew is null
            || shellNew.GetValue("Command") is not null
            || shellNew.GetValue("Handler") is not null
            || shellNew.GetValue("Directory") is not null
            || ext.Equals(".library-ms", StringComparison.OrdinalIgnoreCase)
        )
            return null;

        // ItemName, when present, is the new file's name ("New Bitmap Image"); the menu shows the
        // type's friendly name ("Bitmap image").
        string? itemName = Resolve(shellNew.GetValue("ItemName") as string);
        string friendly =
            FriendlyName(progId)
            ?? (itemName is not null && itemName.StartsWith("New ", StringComparison.Ordinal) ? itemName[4..] : itemName)
            ?? $"{ext.TrimStart('.').ToUpperInvariant()} File";
        string newFileName = (itemName ?? $"New {friendly}") + ext;

        if (shellNew.GetValue("FileName") is string templateFile && FindTemplateFile(templateFile) is { } path)
            return new FileTemplate(friendly, newFileName, SourcePath: path);
        if (shellNew.GetValue("Data") is { } data)
            return new FileTemplate(friendly, newFileName, Data: data as byte[] ?? Encoding.Unicode.GetBytes(data.ToString() ?? string.Empty));
        if (shellNew.GetValue("NullFile") is not null)
            return new FileTemplate(friendly, newFileName);
        return null;
    }

    private static string? FriendlyName(string? progId)
    {
        if (string.IsNullOrEmpty(progId))
            return null;

        using RegistryKey? key = Registry.ClassesRoot.OpenSubKey(progId);
        return Resolve(key?.GetValue("FriendlyTypeName") as string) ?? (key?.GetValue(string.Empty) as string);
    }

    // FileName is either absolute or relative to one of the template folders.
    private static string? FindTemplateFile(string fileName)
    {
        string expanded = Environment.ExpandEnvironmentVariables(fileName);
        if (Path.IsPathRooted(expanded))
            return File.Exists(expanded) ? expanded : null;

        string[] folders =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Templates),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonTemplates),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "ShellNew"),
        ];
        return folders
            .Where(f => !string.IsNullOrEmpty(f))
            .Select(f => Path.Combine(f, expanded))
            .FirstOrDefault(File.Exists);
    }

    // "@%SystemRoot%\system32\shell32.dll,-12345" style resource references.
    private static string? Resolve(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (!value.StartsWith('@'))
            return value;

        StringBuilder buffer = new(512);
        return SHLoadIndirectString(value, buffer, buffer.Capacity, IntPtr.Zero) == 0 ? buffer.ToString() : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder output, int outputSize, IntPtr reserved);
}
