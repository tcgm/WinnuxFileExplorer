namespace FileSurfer.Core.ViewModels;

public record BreadcrumbSegment(string Name, string FullPath, int Index)
{
    public bool IsNotFirst => Index > 0;
}
