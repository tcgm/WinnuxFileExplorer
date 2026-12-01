using Avalonia.Controls;
using Avalonia.Interactivity;
using FileSurfer.Core.ViewModels;

namespace FileSurfer.Core.Views.Dialogs;

/// <summary>
/// Explorer's "Choose Details" dialog (column header menu › More...): show or hide the Details
/// columns, change their order and set their widths. OK applies to the window's columns.
/// </summary>
public partial class ChooseDetailsWindow : Window
{
    private readonly ChooseDetailsModel? _model;
    private readonly DetailsColumnWidths? _columns;

    public ChooseDetailsWindow() => InitializeComponent();

    public ChooseDetailsWindow(DetailsColumnWidths columns)
        : this()
    {
        _columns = columns;
        _model = new ChooseDetailsModel(columns);
        RowsList.ItemsSource = _model.Rows;
        RowsList.SelectedIndex = 1;
    }

    private ChooseDetailsRow? Selected => RowsList.SelectedItem as ChooseDetailsRow;

    private void RowSelected(object? sender, SelectionChangedEventArgs e)
    {
        UpButton.IsEnabled = Selected is { IsFixed: false } && RowsList.SelectedIndex > 1;
        DownButton.IsEnabled = Selected is { IsFixed: false } && RowsList.SelectedIndex < (_model?.Rows.Count ?? 0) - 1;
        WidthBox.Value = Selected is { } row ? (decimal)row.Width : null;
    }

    private void Move(int step)
    {
        if (_model is null)
            return;
        int index = _model.Move(RowsList.SelectedIndex, step);
        RowsList.ItemsSource = null;
        RowsList.ItemsSource = _model.Rows;
        RowsList.SelectedIndex = index;
    }

    private void MoveUpClicked(object? sender, RoutedEventArgs e) => Move(-1);

    private void MoveDownClicked(object? sender, RoutedEventArgs e) => Move(+1);

    private void WidthChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (Selected is { } row && e.NewValue is { } width)
            row.Width = (double)width;
    }

    private void OkClicked(object? sender, RoutedEventArgs e)
    {
        if (_model is not null && _columns is not null)
            _model.ApplyTo(_columns);
        Close();
    }

    private void CancelClicked(object? sender, RoutedEventArgs e) => Close();
}
