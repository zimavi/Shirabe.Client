using Avalonia.Controls;
using Avalonia.Interactivity;

using Shirabe.Client.Views;

namespace Shirabe.Client.Immersive;

public partial class SongDetailsView : UserControl
{
    public SongDetailsView()
    {
        InitializeComponent();
        AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button { Tag: string address }) LinkLauncher.Open(this, address);
        });
    }
}