using System;
using System.Collections.Generic;
using System.Linq;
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
    private double _created = 160;
    private bool _showCreated;
    private double _dimensions = 110;
    private bool _showDimensions;
    private double _length = 90;
    private bool _showLength;

    /// <summary>
    /// The Dimensions column: picture or video size (off by default, as in Explorer).
    /// </summary>
    public double Dimensions
    {
        get => _dimensions;
        set => this.RaiseAndSetIfChanged(ref _dimensions, Clamp(value));
    }

    public bool ShowDimensions
    {
        get => _showDimensions;
        set => this.RaiseAndSetIfChanged(ref _showDimensions, value);
    }

    /// <summary>
    /// The Length column: audio or video play time (off by default, as in Explorer).
    /// </summary>
    public double Length
    {
        get => _length;
        set => this.RaiseAndSetIfChanged(ref _length, Clamp(value));
    }

    public bool ShowLength
    {
        get => _showLength;
        set => this.RaiseAndSetIfChanged(ref _showLength, value);
    }

    public bool ShowCreated
    {
        get => _showCreated;
        set => this.RaiseAndSetIfChanged(ref _showCreated, value);
    }

    /// <summary>
    /// The Date created column (off by default, as in Explorer).
    /// </summary>
    public double Created
    {
        get => _created;
        set => this.RaiseAndSetIfChanged(ref _created, Clamp(value));
    }

    /// <summary>
    /// The columns that can be dragged into another order. Name (with the Recycle Bin's Original
    /// Location) stays first.
    /// </summary>
    public static readonly string[] Movable = ["Modified", "Type", "Size", "Created", "Dimensions", "Length"];

    /// <summary>
    /// The grid column of the first movable column, in the header and in every row.
    /// </summary>
    public const int FirstMovableGridColumn = 3;

    private string[] _order = [.. Movable];

    /// <summary>
    /// Gets the movable columns in their current order.
    /// </summary>
    public IReadOnlyList<string> Order => _order;

    public int ModifiedColumn => GridColumnOf("Modified");
    public int TypeColumn => GridColumnOf("Type");
    public int SizeColumn => GridColumnOf("Size");
    public int CreatedColumn => GridColumnOf("Created");
    public int DimensionsColumn => GridColumnOf("Dimensions");
    public int LengthColumn => GridColumnOf("Length");

    /// <summary>
    /// The grid column <paramref name="column"/> is shown in.
    /// </summary>
    public int GridColumnOf(string column) => FirstMovableGridColumn + Array.IndexOf(_order, column);

    /// <summary>
    /// Moves <paramref name="column"/> to <paramref name="index"/> among the movable columns, as
    /// dragging a column header does in Explorer.
    /// </summary>
    public void MoveColumn(string column, int index)
    {
        if (!_order.Contains(column))
            return;
        List<string> order = _order.Where(c => c != column).ToList();
        order.Insert(Math.Clamp(index, 0, order.Count), column);
        SetOrder(order);
    }

    private void SetOrder(IEnumerable<string>? order)
    {
        // Known columns keep the saved order (each once); columns the saved order doesn't
        // mention (added in a later version) follow in their default place. Anything unknown
        // in an old or edited settings file is dropped.
        List<string> known = (order ?? []).Where(Movable.Contains).Distinct().ToList();
        string[] next = [.. known, .. Movable.Where(c => !known.Contains(c))];
        if (next.SequenceEqual(_order))
            return;
        _order = next;
        this.RaisePropertyChanged(nameof(Order));
        this.RaisePropertyChanged(nameof(ModifiedColumn));
        this.RaisePropertyChanged(nameof(TypeColumn));
        this.RaisePropertyChanged(nameof(SizeColumn));
        this.RaisePropertyChanged(nameof(CreatedColumn));
        this.RaisePropertyChanged(nameof(DimensionsColumn));
        this.RaisePropertyChanged(nameof(LengthColumn));
    }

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
            case nameof(Created):
                Created += delta;
                break;
            case nameof(Dimensions):
                Dimensions += delta;
                break;
            case nameof(Length):
                Length += delta;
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
            Created = Created,
            ShowCreated = ShowCreated,
            Dimensions = Dimensions,
            ShowDimensions = ShowDimensions,
            Length = Length,
            ShowLength = ShowLength,
            Order = string.Join(',', _order),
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
        Created = saved.Created;
        ShowCreated = saved.ShowCreated;
        Dimensions = saved.Dimensions;
        ShowDimensions = saved.ShowDimensions;
        Length = saved.Length;
        ShowLength = saved.ShowLength;
        SetOrder(saved.Order?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
    }
}
