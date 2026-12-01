using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.ViewModels;

namespace FileSurfer.Core.Views.Dialogs;

/// <summary>
/// Explorer's "Replace or Skip Files" (a file conflict: Replace / Skip, with both files compared)
/// and "Confirm Folder Replace" (a folder conflict: merge or skip). Closes with the index of the
/// choice (0 = first, 1 = second) and the "Do this for all conflicts" box, or null on Cancel.
/// </summary>
public partial class ConflictDialogWindow : Window
{
    public ConflictDialogWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// Sets the dialog up for a file conflict.
    /// </summary>
    public void ShowFile(FileConflict conflict)
    {
        string verb = conflict.Move ? "Moving" : "Copying";
        Title = "Replace or Skip Files";
        OperationBlock.Text = $"{verb} \"{conflict.Name}\" from {Folder(conflict.Source.Path)} to {Folder(conflict.Destination.Path)}";
        HeadlineBlock.Text = $"The destination already has a file named \"{conflict.Name}\"";
        FirstText.Text = "Replace the file in the destination";
        SecondText.Text = "Skip this file";
        SourceHeader.Text = conflict.Move ? "File being moved" : "File being copied";
        SourceSize.Text = Size(conflict.Source.Size);
        DestSize.Text = Size(conflict.Destination.Size);
        SourceDate.Text = Date(conflict.Source.Modified, conflict.Destination.Modified);
        DestDate.Text = Date(conflict.Destination.Modified, conflict.Source.Modified);
        ToolTip.SetTip(FirstChoice, "The file already there goes to the Recycle Bin");
        ThirdChoice.IsVisible = true;
    }

    /// <summary>
    /// Sets the dialog up for a folder conflict.
    /// </summary>
    public void ShowFolder(FolderConflict conflict)
    {
        Title = "Confirm Folder Replace";
        OperationBlock.Text = $"This destination already contains a folder named \"{conflict.Name}\".";
        HeadlineBlock.Text = "If any files have the same names, you'll be asked if you want to replace those files.";
        HeadlineBlock.FontSize = 13;
        FirstText.Text = $"Merge the folders (\"{conflict.Name}\" in {Folder(conflict.SourcePath)} into the one in {Folder(conflict.DestinationPath)})";
        FirstText.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        FirstText.MaxWidth = 380;
        SecondText.Text = "Skip this folder";
        CompareGrid.IsVisible = false;
    }

    // The name of the folder holding path ("Downloads"), as Explorer words it.
    private static string Folder(string path)
    {
        string parent = Path.GetDirectoryName(path.TrimEnd('/', '\\')) ?? path;
        string name = Path.GetFileName(parent.TrimEnd('/', '\\'));
        return $"\"{(name.Length > 0 ? name : parent)}\"";
    }

    private static string Size(long? bytes) =>
        bytes is { } b ? $"Size: {PropertiesWindowViewModel.FormatSize(b)}" : string.Empty;

    // Explorer marks the newer one.
    private static string Date(DateTime? mine, DateTime? other) =>
        mine is { } d
            ? $"Date modified: {d:g}{(other is { } o && d > o ? " (newer)" : string.Empty)}"
            : string.Empty;

    private void FirstClicked(object? sender, RoutedEventArgs? e) => Close((0, ForAllBox.IsChecked == true));

    private void SecondClicked(object? sender, RoutedEventArgs? e) => Close((1, ForAllBox.IsChecked == true));

    private void ThirdClicked(object? sender, RoutedEventArgs? e) => Close((2, false));

    private void CancelClicked(object? sender, RoutedEventArgs? e) => Close(null);

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape)
        {
            e.Handled = true;
            CancelClicked(null, null);
        }
    }
}
