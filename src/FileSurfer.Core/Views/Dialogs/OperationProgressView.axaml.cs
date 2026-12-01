using Avalonia.Controls;
using Avalonia.Interactivity;

namespace FileSurfer.Core.Views.Dialogs;

/// <summary>
/// One running operation in the progress window: header, percent, bar, Pause / Cancel and
/// "More details" (current item, time and items remaining, speed graph).
/// </summary>
public partial class OperationProgressView : UserControl
{
    public OperationProgressView() => InitializeComponent();

    private ProgressReporterVm? Vm => DataContext as ProgressReporterVm;

    private void OnCancelClicked(object? sender, RoutedEventArgs e) => Vm?.Cancel();

    private void OnPauseClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm)
        {
            vm.Reporter.IsPaused = !vm.Reporter.IsPaused;
            vm.Sample();
        }
    }

    private void OnDetailsClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm)
            vm.ShowDetails = !vm.ShowDetails;
    }
}
