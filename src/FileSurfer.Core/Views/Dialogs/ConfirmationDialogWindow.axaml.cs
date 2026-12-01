using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace FileSurfer.Core.Views.Dialogs;

/// <summary>
/// Displays a confirmation prompt and returns a yes/no decision.
/// </summary>
public partial class ConfirmationDialogWindow : Window
{
    /// <summary>
    /// Gets the question text shown in the confirmation dialog.
    /// </summary>
    public string Question { get; init; } = string.Empty;

    /// <summary>
    /// Gets the label of the affirmative button.
    /// </summary>
    public string YesText { get; init; } = "Yes";

    /// <summary>
    /// Gets the label of the negative button.
    /// </summary>
    public string NoText { get; init; } = "No";

    /// <summary>
    /// Gets the label of an optional third button that answers null; null hides it.
    /// </summary>
    public string? CancelText { get; init; }

    /// <summary>
    /// Initializes the confirmation dialog window and loads its XAML components.
    /// </summary>
    public ConfirmationDialogWindow() => InitializeComponent();

    protected override void OnOpened(EventArgs e)
    {
        QuestionBlock.Text = Question;
        YesButton.Content = YesText;
        NoButton.Content = NoText;
        CancelButton.Content = CancelText;
        CancelButton.IsVisible = CancelText is not null;
        base.OnOpened(e);
    }

    private void OnYesClicked(object? sender, RoutedEventArgs e) => Close(true);

    private void OnNoClicked(object? sender, RoutedEventArgs e) => Close(false);

    private void OnCancelClicked(object? sender, RoutedEventArgs e) => Close(null);

    // Keyboard shortcuts never confirm: Escape cancels (null), and Enter answers "No" as a safe
    // default (callers include permanent deletion, trusting a changed SSH host key and running a
    // program). Confirming requires clicking the affirmative button.
    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape)
        {
            e.Handled = true;
            Close(null);
        }
        else if (e.Key is Key.Enter)
        {
            e.Handled = true;
            Close(false);
        }
    }
}
