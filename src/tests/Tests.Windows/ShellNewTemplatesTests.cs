using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Windows.Services.FileOperations;
using Xunit.Abstractions;

namespace Tests.Windows;

public class ShellNewTemplatesTests(ITestOutputHelper output)
{
    [Fact]
    public void ReadsRegistryTemplates_WithWellFormedNames()
    {
        IReadOnlyList<FileTemplate> templates = new ShellNewTemplates().GetTemplates();

        foreach (FileTemplate t in templates)
        {
            output.WriteLine($"{t.MenuText} -> {t.NewFileName} ({(t.SourcePath ?? (t.Data is null ? "empty" : $"{t.Data.Length} bytes"))})");
            Assert.False(string.IsNullOrWhiteSpace(t.MenuText));
            Assert.StartsWith("New ", t.NewFileName);
        }
    }
}
