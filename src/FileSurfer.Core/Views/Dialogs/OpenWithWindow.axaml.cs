using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace FileSurfer.Core.Views.Dialogs;

/// <summary>
/// An application offered by the Open with dialog.
/// </summary>
/// <param name="Id">Platform identifier (on Linux, the desktop file ID).</param>
/// <param name="Name">Display name.</param>
/// <param name="IsDefault">Whether it is the current default for the file type.</param>
public sealed record OpenWithChoice(string Id, string Name, bool IsDefault, string? Icon = null);

/// <summary>
/// Explorer's "How do you want to open this file?" dialog: pick an app, optionally make it the
/// default for the file type.
/// </summary>
public partial class OpenWithWindow : Window
{
    private readonly Func<IReadOnlyList<OpenWithChoice>>? _allApps;
    private readonly Action<OpenWithChoice, bool>? _onChosen;

    /// <summary>
    /// Designer constructor.
    /// </summary>
    public OpenWithWindow() => InitializeComponent();

    /// <summary>
    /// Creates the dialog.
    /// </summary>
    /// <param name="filePath">The file being opened.</param>
    /// <param name="apps">Apps for the file's type, default first.</param>
    /// <param name="allApps">Every app, for "More apps".</param>
    /// <param name="onChosen">Called with the chosen app and whether to always use it.</param>
    /// <param name="changeDefault">
    /// Properties' "Change...": only picks the default app for the type ("How do you want to
    /// open .txt files from now on?"), so there is no "Always use" choice and nothing is opened.
    /// </param>
    public OpenWithWindow(
        string filePath,
        IReadOnlyList<OpenWithChoice> apps,
        Func<IReadOnlyList<OpenWithChoice>> allApps,
        Action<OpenWithChoice, bool> onChosen,
        bool changeDefault = false
    )
        : this()
    {
        _allApps = allApps;
        _onChosen = onChosen;

        FileNameBlock.Text = Path.GetFileName(filePath);
        string extension = Path.GetExtension(filePath);
        AlwaysCheckBox.Content = string.IsNullOrEmpty(extension)
            ? "Always use this app to open files of this type"
            : $"Always use this app to open {extension} files";
        if (changeDefault)
        {
            HeadingBlock.Text = string.IsNullOrEmpty(extension)
                ? "How do you want to open files of this type from now on?"
                : $"How do you want to open {extension} files from now on?";
            AlwaysCheckBox.IsChecked = true;
            AlwaysCheckBox.IsVisible = false;
        }

        AppList.ItemsSource = apps;
        if (apps.Count > 0)
            AppList.SelectedIndex = 0;
        else
            ShowAllApps(); // nothing registered for the type: offer everything
    }

    private void ShowAllApps()
    {
        if (_allApps is null)
            return;

        List<OpenWithChoice> current = (AppList.ItemsSource as IEnumerable<OpenWithChoice>)?.ToList() ?? [];
        HashSet<string> shown = current.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        current.AddRange(_allApps().Where(a => !shown.Contains(a.Id)));
        AppList.ItemsSource = current;
        ShowAllButton.IsVisible = false;
    }

    private void ShowAllClicked(object? sender, RoutedEventArgs e) => ShowAllApps();

    private void Choose()
    {
        if (AppList.SelectedItem is not OpenWithChoice choice)
            return;

        _onChosen?.Invoke(choice, AlwaysCheckBox.IsChecked == true);
        Close();
    }

    private void OkClicked(object? sender, RoutedEventArgs e) => Choose();

    private void AppDoubleTapped(object? sender, TappedEventArgs e) => Choose();

    private void CancelClicked(object? sender, RoutedEventArgs e) => Close();

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape)
            Close();
        else if (e.Key is Key.Enter)
            Choose();
    }
}
