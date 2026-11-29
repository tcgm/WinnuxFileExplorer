namespace FileSurfer.Core.ViewModels;

public record BreadcrumbSegment(string Name, string FullPath, int Index, bool HasChevron = true)
{
    public bool IsNotFirst => Index > 0;
}
