using Avalonia.Controls;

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
}