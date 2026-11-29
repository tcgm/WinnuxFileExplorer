using System;
using System.Collections.Generic;
using System.IO;

namespace FileSurfer.Core.Services.FileOperations;

/// <summary>
/// A "New ▸" menu entry: a kind of file that can be created from a template.
/// </summary>
/// <param name="MenuText">Text in the New menu, e.g. "Microsoft Word Document".</param>
/// <param name="NewFileName">Name of the created file, e.g. "New Microsoft Word Document.docx".</param>
/// <param name="SourcePath">File whose content is copied; <see langword="null"/> for an empty file.</param>
/// <param name="Data">Content to write when there is no source file.</param>
public sealed record FileTemplate(
    string MenuText,
    string NewFileName,
    string? SourcePath = null,
    byte[]? Data = null
)
{
    /// <summary>
    /// Writes the new file's content to <paramref name="path"/> (which must not exist).
    /// </summary>
    public void CreateAt(string path)
    {
        if (SourcePath is not null)
        {
            File.Copy(SourcePath, path, overwrite: false);
            return;
        }

        using FileStream stream = new(path, FileMode.CreateNew, FileAccess.Write);
        if (Data is { Length: > 0 })
            stream.Write(Data);
    }
}

/// <summary>
/// Lists the templates offered by the platform's New menu.
/// </summary>
public interface ITemplateProvider
{
    /// <summary>
    /// Gets the templates, in menu order. Cheap to call repeatedly (implementations cache).
    /// </summary>
    public IReadOnlyList<FileTemplate> GetTemplates();
}

/// <summary>
/// Freedesktop-style templates: every file in a folder (the XDG Templates folder) is a template,
/// named after its file name without extension, as GNOME Files and Dolphin do.
/// </summary>
public sealed class FolderTemplateProvider : ITemplateProvider
{
    private readonly Func<string?> _folder;

    public FolderTemplateProvider(Func<string?> folder) => _folder = folder;

    public IReadOnlyList<FileTemplate> GetTemplates()
    {
        List<FileTemplate> templates = new();
        if (_folder() is not { } dir || !Directory.Exists(dir))
            return templates;

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return templates;
        }

        foreach (string file in files)
        {
            string name = Path.GetFileName(file);
            if (name.StartsWith('.'))
                continue;
            templates.Add(new FileTemplate(Path.GetFileNameWithoutExtension(file), name, SourcePath: file));
        }
        templates.Sort((a, b) => string.Compare(a.MenuText, b.MenuText, StringComparison.CurrentCultureIgnoreCase));
        return templates;
    }
}
