using Avalonia.Controls;

namespace Shirabe.Client.Views;

public partial class ApplyView : UserControl
{
    public ApplyView()
    {
        InitializeComponent();
        // It opens below whatever the person pressed, often out of sight; it grows when its rows arrive.
        SizeChanged += (_, _) => this.BringIntoView();
    }
}