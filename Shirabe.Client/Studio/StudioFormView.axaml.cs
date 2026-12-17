using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Shirabe.Client.Studio;

public partial class StudioFormView : UserControl
{
    public StudioFormView()
    {
        InitializeComponent();
    }

    private void OnRowMenuClick(object? sender, RoutedEventArgs e)
    {
        var row = ((Visual)sender!).GetVisualAncestors().OfType<Control>().First(c => c.ContextMenu is not null);
        row.ContextMenu!.Open(row);
    }
}