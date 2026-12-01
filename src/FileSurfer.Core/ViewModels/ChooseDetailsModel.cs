using System;
using System.Collections.Generic;
using System.Linq;
using ReactiveUI;

namespace FileSurfer.Core.ViewModels;

/// <summary>
/// One column in Explorer's "Choose Details" dialog.
/// </summary>
public sealed class ChooseDetailsRow : ReactiveObject
{
    public ChooseDetailsRow(string key, string label, bool visible, double width, bool fixedColumn)
    {
        Key = key;
        Label = label;
        _visible = visible;
        _width = width;
        IsFixed = fixedColumn;
    }

    public string Key { get; }
    public string Label { get; }

    /// <summary>
    /// Gets whether the column can't be hidden or moved (Name, as in Explorer).
    /// </summary>
    public bool IsFixed { get; }

    public bool CanToggle => !IsFixed;

    public bool Visible
    {
        get => _visible;
        set => this.RaiseAndSetIfChanged(ref _visible, IsFixed || value);
    }
    private bool _visible;

    public double Width
    {
        get => _width;
        set => this.RaiseAndSetIfChanged(ref _width, Math.Max(DetailsColumnWidths.MinWidth, value));
    }
    private double _width;
}

/// <summary>
/// The "Choose Details" dialog's state: which Details columns show, in what order and how wide.
/// Edited on a copy and applied to <see cref="DetailsColumnWidths"/> on OK.
/// </summary>
public sealed class ChooseDetailsModel
{
    private static readonly Dictionary<string, string> Labels = new()
    {
        ["Name"] = "Name",
        ["Modified"] = "Date modified",
        ["Type"] = "Type",
        ["Size"] = "Size",
        ["Created"] = "Date created",
        ["Dimensions"] = "Dimensions",
        ["Length"] = "Length",
    };

    /// <summary>
    /// Gets the rows: Name first, then the movable columns in their current order.
    /// </summary>
    public List<ChooseDetailsRow> Rows { get; }

    public ChooseDetailsModel(DetailsColumnWidths columns)
    {
        Rows = [new ChooseDetailsRow("Name", Labels["Name"], true, columns.Name, fixedColumn: true)];
        foreach (string key in columns.Order)
            Rows.Add(new ChooseDetailsRow(key, Labels[key], IsShown(columns, key), WidthOf(columns, key), fixedColumn: false));
    }

    /// <summary>
    /// Moves the row at <paramref name="index"/> up (-1) or down (+1); Name stays first.
    /// Returns the row's new index.
    /// </summary>
    public int Move(int index, int step)
    {
        int target = index + step;
        if (index < 0 || index >= Rows.Count || Rows[index].IsFixed || target < 1 || target >= Rows.Count)
            return index;
        (Rows[index], Rows[target]) = (Rows[target], Rows[index]);
        return target;
    }

    /// <summary>
    /// Applies visibility, order and widths to <paramref name="columns"/>.
    /// </summary>
    public void ApplyTo(DetailsColumnWidths columns)
    {
        List<ChooseDetailsRow> movable = Rows.Where(r => !r.IsFixed).ToList();
        for (int i = 0; i < movable.Count; i++)
            columns.MoveColumn(movable[i].Key, i);
        foreach (ChooseDetailsRow row in Rows)
        {
            switch (row.Key)
            {
                case "Name":
                    columns.Name = row.Width;
                    break;
                case "Modified":
                    columns.Modified = row.Width;
                    columns.ShowModified = row.Visible;
                    break;
                case "Type":
                    columns.Type = row.Width;
                    columns.ShowType = row.Visible;
                    break;
                case "Size":
                    columns.Size = row.Width;
                    columns.ShowSize = row.Visible;
                    break;
                case "Created":
                    columns.Created = row.Width;
                    columns.ShowCreated = row.Visible;
                    break;
                case "Dimensions":
                    columns.Dimensions = row.Width;
                    columns.ShowDimensions = row.Visible;
                    break;
                case "Length":
                    columns.Length = row.Width;
                    columns.ShowLength = row.Visible;
                    break;
            }
        }
    }

    private static bool IsShown(DetailsColumnWidths c, string key) =>
        key switch
        {
            "Modified" => c.ShowModified,
            "Type" => c.ShowType,
            "Size" => c.ShowSize,
            "Created" => c.ShowCreated,
            "Dimensions" => c.ShowDimensions,
            "Length" => c.ShowLength,
            _ => true,
        };

    private static double WidthOf(DetailsColumnWidths c, string key) =>
        key switch
        {
            "Modified" => c.Modified,
            "Type" => c.Type,
            "Size" => c.Size,
            "Created" => c.Created,
            "Dimensions" => c.Dimensions,
            "Length" => c.Length,
            _ => c.Name,
        };
}
