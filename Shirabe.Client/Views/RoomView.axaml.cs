using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

using Shirabe.Client.Localization;
using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class RoomView : UserControl
{
    public RoomView() => InitializeComponent();

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not RoomViewModel { Invite: { } invite } ||
            TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;

        await clipboard.SetTextAsync(invite);
        CopyButton.Content = Loc.Get("About_Copied");
        await Task.Delay(1500);
        CopyButton.Content = Loc.Get("Room_Copy");
    }
}