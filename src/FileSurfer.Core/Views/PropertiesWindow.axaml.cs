using System;
using System.Linq;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using FileSurfer.Core.ViewModels;

namespace FileSurfer.Core.Views;

/// <summary>
/// Explorer-style property sheet for a file or folder (General and Permissions tabs).
/// </summary>
public partial class PropertiesWindow : Window
{
    private readonly CancellationTokenSource _cts = new();

    /// <summary>
    /// Initializes the properties window and loads its XAML components.
    /// </summary>
    public PropertiesWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);
    }

    private PropertiesWindowViewModel? Vm => DataContext as PropertiesWindowViewModel;

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (Vm is not { } vm)
            return;

        if (vm.InitialTab is { } tab && Tabs.Items.OfType<TabItem>().FirstOrDefault(t => Equals(t.Header, tab)) is { } item)
            Tabs.SelectedItem = item;
        _ = vm.LoadDetailsAsync(_cts.Token);
        await vm.MeasureAsync(_cts.Token);
    }

    protected override void OnClosed(EventArgs e)
    {
        // Stop measuring a large folder once nobody is looking.
        _cts.Cancel();
        _cts.Dispose();
        base.OnClosed(e);
    }

    private void OkClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm?.Apply() is not false)
            Close();
    }

    private void CancelClicked(object? sender, RoutedEventArgs e) => Close();

    private void ApplyClicked(object? sender, RoutedEventArgs e) => Vm?.Apply();

    private void ChangeOpensWithClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is { ChangeOpensWith: { } change } vm)
            change(vm, this);
    }

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key is Key.Enter)
        {
            e.Handled = true;
            OkClicked(null, e);
        }
    }
}
