using System;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;

namespace FileSurfer.Core.Views.Dialogs;

/// <summary>
/// Windows 10's progress window for several file operations at once: one window for the whole
/// app ("2 operations running"), each operation with its own bar, Pause, Cancel and details. It
/// opens with the first operation and closes when the last one ends. UI thread only.
/// </summary>
public partial class CombinedProgressWindow : Window
{
    private static CombinedProgressWindow? _current;

    private readonly ObservableCollection<ProgressReporterVm> _operations = [];
    private readonly DispatcherTimer _timer;

    public CombinedProgressWindow()
    {
        InitializeComponent();
        OperationsList.ItemsSource = _operations;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => Tick());
    }

    /// <summary>
    /// Gets the open window, if any (conflict questions are shown on top of it).
    /// </summary>
    public static CombinedProgressWindow? Current => _current;

    /// <summary>
    /// Adds an operation, opening the window if it isn't open.
    /// </summary>
    public static void Add(ProgressReporterVm operation)
    {
        if (_current is null)
        {
            _current = new CombinedProgressWindow();
            _current._operations.Add(operation);
            _current.Tick();
            _current._timer.Start();
            _current.Show();
            return;
        }
        _current._operations.Add(operation);
        _current.Tick();
    }

    /// <summary>
    /// Removes a finished operation; the window closes with the last one.
    /// </summary>
    public static void Remove(ProgressReporterVm operation)
    {
        if (_current is not { } window || !window._operations.Remove(operation))
            return;
        if (window._operations.Count == 0)
            window.CloseProgrammatically();
        else
            window.Tick();
    }

    private bool _closingProgrammatically;

    private void CloseProgrammatically()
    {
        _closingProgrammatically = true;
        Close();
    }

    private void Tick()
    {
        foreach (ProgressReporterVm op in _operations)
            op.Sample();
        Title = _operations.Count switch
        {
            0 => string.Empty,
            1 => _operations[0].WindowTitle,
            int n => $"{n} operations running",
        };
    }

    // Closing the window (its X) cancels every operation that can be cancelled; it can't be
    // closed while one that can't be is running.
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_closingProgrammatically)
        {
            if (_operations.Any(o => !o.CanCancel))
            {
                e.Cancel = true;
                return;
            }
            foreach (ProgressReporterVm op in _operations.ToList())
                op.Cancel();
            e.Cancel = true; // each operation removes itself as it stops
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        if (ReferenceEquals(_current, this))
            _current = null;
        base.OnClosed(e);
    }
}
