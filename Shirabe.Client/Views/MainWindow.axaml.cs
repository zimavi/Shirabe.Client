using Avalonia.Controls;
using Avalonia.Input;

namespace Shirabe.Client.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        if (!OperatingSystem.IsMacOS()) return;

        // macOS draws its own window buttons over the content; TitleBarView and SidebarView make room for them.
        WindowDecorations = WindowDecorations.Full;
        ExtendClientAreaTitleBarHeightHint = 40;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        // Cmd+W closes a window on macOS, unless the user gave the key to a shortcut (which marks it handled).
        if (e.Handled || !OperatingSystem.IsMacOS() || e is not { Key: Key.W, KeyModifiers: KeyModifiers.Meta }) return;
        e.Handled = true;
        Close();
    }
}