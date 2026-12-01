namespace FileSurfer.Core.Models;

/// <summary>
/// The Details view's column widths and shown columns, kept between sessions.
/// </summary>
public sealed record DetailsColumns
{
    public double Name { get; init; } = 260;
    public double Modified { get; init; } = 160;
    public double Type { get; init; } = 130;
    public double Size { get; init; } = 90;
    public double Original { get; init; } = 220;
    public bool ShowModified { get; init; } = true;
    public bool ShowType { get; init; } = true;
    public bool ShowSize { get; init; } = true;
    public double Created { get; init; } = 160;
    public bool ShowCreated { get; init; } = false;
    public double Dimensions { get; init; } = 110;
    public bool ShowDimensions { get; init; } = false;
    public double Length { get; init; } = 90;
    public bool ShowLength { get; init; } = false;

    /// <summary>
    /// The order of the movable columns after Name, comma-separated (e.g. "Type,Modified,Size").
    /// </summary>
    public string Order { get; init; } = "Modified,Type,Size,Created,Dimensions,Length";
}
