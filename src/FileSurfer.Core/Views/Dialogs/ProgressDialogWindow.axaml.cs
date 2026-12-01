using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using FileSurfer.Core.Services.Dialogs;
using ReactiveUI;

namespace FileSurfer.Core.Views.Dialogs;

/// <summary>
/// Explorer's file-operation progress dialog: percent complete, Pause / Cancel, and "More
/// details" with the current item, time and items remaining, and a speed graph.
/// </summary>
public partial class ProgressDialogWindow : Window
{
    /// <summary>
    /// Gets the progress reporter used as the dialog data source.
    /// </summary>
    public required ProgressReporter Reporter { get; init; }

    /// <summary>
    /// Gets the cancellation token source used to cancel the active operation.
    /// </summary>
    public required CancellationTokenSource? Cts { get; init; }

    private ProgressReporterVm? _vm;
    private DispatcherTimer? _timer;

    /// <summary>
    /// Initializes the progress dialog window and loads its XAML components.
    /// </summary>
    public ProgressDialogWindow() => InitializeComponent();

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _vm = new ProgressReporterVm(Reporter, Cts, Title ?? string.Empty);
        DataContext = _vm;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => Tick());
        _timer.Start();
        Tick();
    }

    private void Tick()
    {
        if (_vm is null)
            return;
        _vm.Sample();
        Title = _vm.WindowTitle;
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer?.Stop();
        base.OnClosed(e);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!e.IsProgrammatic && Cts is null)
            e.Cancel = true;
        else
        {
            base.OnClosing(e);
            Cancel();
        }
    }

    private void Cancel()
    {
        // A paused operation has to wake up to notice the cancellation.
        Reporter.IsPaused = false;
        if (Cts is not null && !Cts.IsCancellationRequested)
            Cts.Cancel();
    }

    private void OnCancelClicked(object? sender = null, RoutedEventArgs? e = null) => Cancel();

    private void OnPauseClicked(object? sender, RoutedEventArgs e)
    {
        Reporter.IsPaused = !Reporter.IsPaused;
        Tick();
    }

    private void OnDetailsClicked(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            _vm.ShowDetails = !_vm.ShowDetails;
    }
}

/// <summary>
/// View model of the progress dialog. <see cref="Sample"/> is called on a timer and turns the
/// reporter's counters into display text.
/// </summary>
[SuppressMessage(
    "ReSharper",
    "UnusedMember.Global",
    Justification = "Properties are used by the progress dialog."
)]
public sealed class ProgressReporterVm : ReactiveObject
{
    /// <summary>
    /// Width and height of the speed graph, in pixels.
    /// </summary>
    public const double GraphWidth = 500;
    public const double GraphHeight = 56;

    private readonly TransferStats _stats = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _wasPaused;

    /// <summary>
    /// Gets the current progress reporter state.
    /// </summary>
    public ProgressReporter Reporter { get; }

    /// <summary>
    /// Gets the cancellation token source used by the dialog.
    /// </summary>
    public CancellationTokenSource? Cts { get; }

    /// <summary>
    /// Gets the operation's description ("Copying files").
    /// </summary>
    public string Header { get; }

    public ProgressReporterVm(ProgressReporter reporter, CancellationTokenSource? cts, string header = "")
    {
        Reporter = reporter;
        Cts = cts;
        Header = header;
    }

    /// <summary>
    /// Gets whether Pause / Cancel are offered.
    /// </summary>
    public bool CanCancel => Cts is not null;

    /// <summary>
    /// Cancels the operation (waking it first if it is paused, so it notices).
    /// </summary>
    public void Cancel()
    {
        Reporter.IsPaused = false;
        try
        {
            if (Cts is { IsCancellationRequested: false } cts)
                cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already finished.
        }
    }

    public bool ShowDetails
    {
        get => _showDetails;
        set
        {
            this.RaiseAndSetIfChanged(ref _showDetails, value);
            this.RaisePropertyChanged(nameof(DetailsToggleText));
        }
    }
    private bool _showDetails;

    public string DetailsToggleText => ShowDetails ? "Fewer details" : "More details";

    public string WindowTitle
    {
        get => _windowTitle;
        private set => this.RaiseAndSetIfChanged(ref _windowTitle, value);
    }
    private string _windowTitle = string.Empty;

    public string PercentText
    {
        get => _percentText;
        private set => this.RaiseAndSetIfChanged(ref _percentText, value);
    }
    private string _percentText = string.Empty;

    public string TimeRemainingText
    {
        get => _timeRemainingText;
        private set => this.RaiseAndSetIfChanged(ref _timeRemainingText, value);
    }
    private string _timeRemainingText = "Calculating...";

    public string ItemsRemainingText
    {
        get => _itemsRemainingText;
        private set => this.RaiseAndSetIfChanged(ref _itemsRemainingText, value);
    }
    private string _itemsRemainingText = string.Empty;

    public string SpeedText
    {
        get => _speedText;
        private set => this.RaiseAndSetIfChanged(ref _speedText, value);
    }
    private string _speedText = string.Empty;

    /// <summary>
    /// Gets whether byte figures (speed, time remaining, graph) are known.
    /// </summary>
    public bool HasBytes
    {
        get => _hasBytes;
        private set => this.RaiseAndSetIfChanged(ref _hasBytes, value);
    }
    private bool _hasBytes;

    /// <summary>
    /// Gets the speed graph's filled area: x is progress, y is speed (top = fastest so far).
    /// </summary>
    public IList<Point> GraphPoints
    {
        get => _graphPoints;
        private set => this.RaiseAndSetIfChanged(ref _graphPoints, value);
    }
    private IList<Point> _graphPoints = [];

    /// <summary>
    /// Gets the vertical position of the current-speed line on the graph.
    /// </summary>
    public double SpeedLineY
    {
        get => _speedLineY;
        private set => this.RaiseAndSetIfChanged(ref _speedLineY, value);
    }
    private double _speedLineY = GraphHeight;

    /// <summary>
    /// Updates the display from the reporter.
    /// </summary>
    public void Sample()
    {
        bool paused = Reporter.IsPaused;
        long total = Reporter.TotalBytes;
        long done = Math.Min(Reporter.DoneBytes, total);
        HasBytes = total > 0;

        double fraction = HasBytes
            ? (double)done / total
            : Reporter.IsIndeterminate || double.IsNaN(Reporter.Fraction) ? double.NaN : Reporter.Fraction;
        if (HasBytes)
            Reporter.SetFraction(fraction);

        string percent = double.IsNaN(fraction) ? string.Empty : $"{(int)(fraction * 100)}% complete";
        PercentText = paused ? (percent.Length > 0 ? $"Paused - {percent}" : "Paused") : percent;
        WindowTitle = PercentText.Length > 0 ? PercentText : Header;

        int items = Math.Max(0, Reporter.TotalItems - Reporter.DoneItems);
        ItemsRemainingText = HasBytes
            ? $"{items} ({TransferStats.FormatBytes(total - done)})"
            : items.ToString();

        if (!HasBytes)
            return;

        if (paused)
        {
            _wasPaused = true;
            TimeRemainingText = "Paused";
            SpeedText = "Speed: 0 bytes/s";
            return;
        }
        if (_wasPaused)
        {
            _wasPaused = false;
            _stats.Reset();
        }

        _stats.Add(_clock.Elapsed, done, total);
        TimeRemainingText = TransferStats.FormatTimeRemaining(_stats.TimeRemaining);
        SpeedText = $"Speed: {TransferStats.FormatSpeed(_stats.BytesPerSecond)}";
        UpdateGraph();
    }

    private void UpdateGraph()
    {
        IReadOnlyList<(double Fraction, double Speed)> history = _stats.History;
        if (history.Count == 0)
            return;

        double max = history.Max(h => h.Speed);
        if (max <= 0)
            return;

        double Y(double speed) => GraphHeight - speed / max * (GraphHeight - 4);
        List<Point> points = [new(0, GraphHeight)];
        foreach ((double f, double s) in history)
            points.Add(new(f * GraphWidth, Y(s)));
        points.Add(new(history[^1].Fraction * GraphWidth, GraphHeight));
        GraphPoints = points;
        SpeedLineY = Y(_stats.BytesPerSecond);
    }
}
