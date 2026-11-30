using System;
using System.Collections.Generic;
using System.IO;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Windows.Services.Shell;

/// <summary>
/// Hide selected items on Windows: the Hidden attribute, as Explorer sets it.
/// </summary>
public sealed class HiddenAttribute : IHiddenItems
{
    public IResult SetHidden(IReadOnlyList<string> paths, bool hidden)
    {
        Result result = Result.Ok();
        foreach (string path in paths)
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                File.SetAttributes(path, hidden ? attributes | FileAttributes.Hidden : attributes & ~FileAttributes.Hidden);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.MergeResult(SimpleResult.Error($"\"{path}\": {ex.Message}"));
            }
        }
        return result;
    }
}
