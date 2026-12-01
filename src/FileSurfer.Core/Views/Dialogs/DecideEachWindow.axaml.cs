using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using FileSurfer.Core.Services.FileOperations;
using FileSurfer.Core.ViewModels;
using ReactiveUI;

namespace FileSurfer.Core.Views.Dialogs;

/// <summary>
/// One clashing file in "Let me decide for each file": which version(s) to keep.
/// </summary>
public sealed class DecideEachRow : ReactiveObject
{
    public DecideEachRow(FileConflict conflict)
    {
        Conflict = conflict;
        Name = conflict.Name;
        SourceDate = Date(conflict.Source.Modified, conflict.Destination.Modified);
        DestinationDate = Date(conflict.Destination.Modified, conflict.Source.Modified);
        SourceSize = Size(conflict.Source.Size);
        DestinationSize = Size(conflict.Destination.Size);
    }

    public FileConflict Conflict { get; }
    public string Name { get; }
    public string SourceDate { get; }
    public string DestinationDate { get; }
    public string SourceSize { get; }
    public string DestinationSize { get; }

    public bool KeepSource
    {
        get => _keepSource;
        set => this.RaiseAndSetIfChanged(ref _keepSource, value);
    }
    private bool _keepSource;

    public bool KeepDestination
    {
        get => _keepDestination;
        set => this.RaiseAndSetIfChanged(ref _keepDestination, value);
    }
    private bool _keepDestination;

    /// <summary>
    /// The decision; null when neither side is ticked (the file is skipped).
    /// </summary>
    public KeepChoice? Choice =>
        (KeepSource, KeepDestination) switch
        {
            (true, true) => KeepChoice.Both,
            (true, false) => KeepChoice.Source,
            (false, true) => KeepChoice.Destination,
            _ => null,
        };

    private static string Size(long? bytes) => bytes is { } b ? PropertiesWindowViewModel.FormatSize(b) : string.Empty;

    // Explorer marks the newer one.
    private static string Date(DateTime? mine, DateTime? other) =>
        mine is { } d ? $"{d:g}{(other is { } o && d > o ? " (newer)" : string.Empty)}" : string.Empty;
}

/// <summary>
/// Explorer's "Let me decide for each file": every clash of a copy or move at once, with both
/// versions side by side. Ticking one side keeps that version, both keeps both (the incoming
/// one renamed), neither skips the file. Closes with the decisions by destination path, or null
/// on Cancel.
/// </summary>
public partial class DecideEachWindow : Window
{
    private readonly List<DecideEachRow> _rows = [];

    public DecideEachWindow() => InitializeComponent();

    public DecideEachWindow(IReadOnlyList<FileConflict> conflicts)
        : this()
    {
        _rows = conflicts.Select(c => new DecideEachRow(c)).ToList();
        RowsList.ItemsSource = _rows;
        string verb = conflicts.FirstOrDefault()?.Move == true ? "moving" : "copying";
        HeadlineBlock.Text = $"Which files do you want to keep? ({_rows.Count} conflict{(_rows.Count == 1 ? "" : "s")} while {verb})";
        AllSourceBox.Content = $"Files from {Folder(conflicts.FirstOrDefault()?.Source.Path)}";
        AllDestinationBox.Content = $"Files already in {Folder(conflicts.FirstOrDefault()?.Destination.Path)}";
        foreach (DecideEachRow row in _rows)
            row.PropertyChanged += (_, _) => UpdateSummary();
        UpdateSummary();
        AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);
    }

    private static string Folder(string? path)
    {
        if (path is null)
            return "the source";
        string parent = Path.GetDirectoryName(path.TrimEnd('/', '\\')) ?? path;
        string name = Path.GetFileName(parent.TrimEnd('/', '\\'));
        return name.Length > 0 ? name : parent;
    }

    private void UpdateSummary()
    {
        int keepBoth = _rows.Count(r => r.Choice == KeepChoice.Both);
        int replace = _rows.Count(r => r.Choice == KeepChoice.Source);
        int skip = _rows.Count - keepBoth - replace;
        SummaryBlock.Text = $"{replace} to replace, {keepBoth} to keep both, {skip} to skip";
        AllSourceBox.IsChecked = _rows.All(r => r.KeepSource) ? true : _rows.Any(r => r.KeepSource) ? null : false;
        AllDestinationBox.IsChecked = _rows.All(r => r.KeepDestination) ? true : _rows.Any(r => r.KeepDestination) ? null : false;
    }

    private void AllSourceClicked(object? sender, RoutedEventArgs e)
    {
        bool value = !_rows.All(r => r.KeepSource);
        foreach (DecideEachRow row in _rows)
            row.KeepSource = value;
    }

    private void AllDestinationClicked(object? sender, RoutedEventArgs e)
    {
        bool value = !_rows.All(r => r.KeepDestination);
        foreach (DecideEachRow row in _rows)
            row.KeepDestination = value;
    }

    private void ContinueClicked(object? sender, RoutedEventArgs e) =>
        Close(
            (IReadOnlyDictionary<string, KeepChoice>)_rows
                .ToDictionary(r => r.Conflict.Destination.Path, r => r.Choice ?? KeepChoice.Destination, StringComparer.Ordinal)
        );

    private void CancelClicked(object? sender, RoutedEventArgs e) => Close(null);

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape)
        {
            e.Handled = true;
            Close(null);
        }
    }
}
