using Avalonia.Controls;
using Avalonia.Interactivity;

using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class ChangelogView : UserControl
{
    public ChangelogView()
    {
        InitializeComponent();
        Loaded += (_, _) => CloseButton.Focus(); // Enter and Escape work at once
    }

    private void OnOpenReleasePage(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ChangelogViewModel dialog) LinkLauncher.Open(this, dialog.ReleasePage);
    }
}