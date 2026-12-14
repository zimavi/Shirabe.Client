using Avalonia;
using Avalonia.Controls;

namespace Shirabe.Client.Views;

public partial class SidebarView : UserControl
{
    public SidebarView()
    {
        InitializeComponent();
        if (OperatingSystem.IsMacOS()) Card.Margin = new Thickness(10, 32, 0, 10); // the lights end about 20 down
    }
}