using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FileSurfer.Core.Services.Dialogs;

namespace FileSurfer.Core.Views.Dialogs;

/// <summary>
/// Explorer's "Extract Compressed (Zipped) Folders" dialog: a destination folder (prefilled
/// with the archive's name next to it), Browse..., and "Show extracted files when complete".
/// Closes with an <see cref="ExtractAllChoice"/>, or <see langword="null"/> when cancelled.
/// </summary>
public partial class ExtractAllWindow : Window
{
    /// <summary>
    /// Gets the destination shown when the dialog opens.
    /// </summary>
    public string SuggestedDestination { get; init; } = string.Empty;

    public ExtractAllWindow()
    {
        InitializeComponent();
        // Tunnel so Enter/Escape work whichever control has focus.
        AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        DestinationBox.Text = SuggestedDestination;
        DestinationBox.Focus();
        DestinationBox.SelectAll();
    }

    private async void BrowseClicked(object? sender, RoutedEventArgs e)
    {
        IStorageFolder? start = await TryGetFolderAsync(DestinationBox.Text);
        var folders = await StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                Title = "Select a destination",
                AllowMultiple = false,
                SuggestedStartLocation = start,
            }
        );
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
            DestinationBox.Text = path;
    }

    private async Task<IStorageFolder?> TryGetFolderAsync(string? path)
    {
        try
        {
            string? dir = System.IO.Path.GetDirectoryName(path);
            return string.IsNullOrEmpty(dir) ? null : await StorageProvider.TryGetFolderFromPathAsync(dir);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void ExtractClicked(object? sender, RoutedEventArgs? e)
    {
        if (string.IsNullOrWhiteSpace(DestinationBox.Text))
            return;
        Close(new ExtractAllChoice(DestinationBox.Text.Trim(), ShowWhenDoneBox.IsChecked == true));
    }

    private void CancelClicked(object? sender, RoutedEventArgs? e) => Close(null);

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter && ExtractButton.IsEnabled)
        {
            e.Handled = true;
            ExtractClicked(null, null);
        }
        else if (e.Key is Key.Escape)
        {
            e.Handled = true;
            CancelClicked(null, null);
        }
    }
}
