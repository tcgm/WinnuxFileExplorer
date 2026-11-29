using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Core.Views.Dialogs;

/// <summary>
/// Windows' "Enter network credentials" for a share that wants a login. Closes with the
/// <see cref="NetworkCredentials"/> (used once, never stored) or null when cancelled.
/// </summary>
public partial class CredentialsWindow : Window
{
    public required NetworkAuthRequest Request { get; init; }

    public CredentialsWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, KeyPressed, RoutingStrategies.Tunnel);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        MessageBlock.Text = Request.Message;
        RetryBlock.IsVisible = Request.Retry;
        UserBox.Text = Request.DefaultUser;
        UserBox.IsVisible = Request.NeedsUser;
        DomainBox.Text = Request.DefaultDomain;
        DomainBox.IsVisible = Request.NeedsDomain;
        (Request.NeedsUser && string.IsNullOrEmpty(Request.DefaultUser) ? UserBox : PasswordBox).Focus();
    }

    private void OkClicked(object? sender, RoutedEventArgs? e) =>
        Close(new NetworkCredentials(UserBox.Text ?? string.Empty, DomainBox.Text ?? string.Empty, PasswordBox.Text ?? string.Empty));

    private void CancelClicked(object? sender, RoutedEventArgs? e) => Close(null);

    private void KeyPressed(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter)
        {
            e.Handled = true;
            OkClicked(null, null);
        }
        else if (e.Key is Key.Escape)
        {
            e.Handled = true;
            CancelClicked(null, null);
        }
    }
}
