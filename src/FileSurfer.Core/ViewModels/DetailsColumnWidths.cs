using System;
using ReactiveUI;

namespace FileSurfer.Core.ViewModels;

/// <summary>
/// Widths of the Details view columns, shared by the column headers and every row so that
/// dragging a header's edge resizes the whole column (as in Explorer).
/// </summary>
public sealed class DetailsColumnWidths : ReactiveObject
{
    /// <summary>
    /// The narrowest a column can be dragged.
    /// </summary>
    public const double MinWidth = 50;

    private double _name = 260;
    private double _modified = 160;
    private double _type = 130;
    private double _size = 90;
    private double _original = 220;
    private bool _showModified = true;
    private bool _showType = true;
    private bool _showSize = true;

    // Column chooser (right-click a column header). Name is always shown, as in Explorer.
    public bool ShowModified
    {
        get => _showModified;
        set => this.RaiseAndSetIfChanged(ref _showModified, value);
    }

    public bool ShowType
    {
        get => _showType;
        set => this.RaiseAndSetIfChanged(ref _showType, value);
    }

    public bool ShowSize
    {
        get => _showSize;
        set => this.RaiseAndSetIfChanged(ref _showSize, value);
    }

    public double Name
    {
        get => _name;
        set => this.RaiseAndSetIfChanged(ref _name, Clamp(value));
    }

    public double Modified
    {
        get => _modified;
        set => this.RaiseAndSetIfChanged(ref _modified, Clamp(value));
    }

    public double Type
    {
        get => _type;
        set => this.RaiseAndSetIfChanged(ref _type, Clamp(value));
    }

    /// <summary>
    /// The Recycle Bin's Original Location column.
    /// </summary>
    public double Original
    {
        get => _original;
        set => this.RaiseAndSetIfChanged(ref _original, Clamp(value));
    }

    public double Size
    {
        get => _size;
        set => this.RaiseAndSetIfChanged(ref _size, Clamp(value));
    }

    /// <summary>
    /// Size all columns to fit: each column as wide as its widest text (including its header),
    /// plus <paramref name="padding"/>.
    /// </summary>
    public void SizeToFit(double name, double modified, double type, double size, double padding = 16)
    {
        Name = name + padding;
        Modified = modified + padding;
        Type = type + padding;
        Size = size + padding;
    }

    /// <summary>
    /// Widens or narrows the column named <paramref name="column"/> ("Name", "Modified", "Type"
    /// or "Size") by <paramref name="delta"/> pixels.
    /// </summary>
    public void Resize(string column, double delta)
    {
        switch (column)
        {
            case nameof(Name):
                Name += delta;
                break;
            case nameof(Modified):
                Modified += delta;
                break;
            case nameof(Type):
                Type += delta;
                break;
            case nameof(Size):
                Size += delta;
                break;
            case nameof(Original):
                Original += delta;
                break;
        }
    }

    private static double Clamp(double width) => Math.Max(MinWidth, width);

    /// <summary>
    /// The widths and shown columns, as saved in settings.
    /// </summary>
    public Models.DetailsColumns Snapshot() =>
        new()
        {
            Name = Name,
            Modified = Modified,
            Type = Type,
            Size = Size,
            Original = Original,
            ShowModified = ShowModified,
            ShowType = ShowType,
            ShowSize = ShowSize,
        };

    /// <summary>
    /// Applies saved widths and shown columns.
    /// </summary>
    public void Restore(Models.DetailsColumns saved)
    {
        Name = saved.Name;
        Modified = saved.Modified;
        Type = saved.Type;
        Size = saved.Size;
        Original = saved.Original;
        ShowModified = saved.ShowModified;
        ShowType = saved.ShowType;
        ShowSize = saved.ShowSize;
    }
}
