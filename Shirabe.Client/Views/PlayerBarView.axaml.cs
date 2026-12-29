using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

using Shirabe.Client.Localization;
using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class PlayerBarView : UserControl
{
    private const double LabelledFrom = 946; // a window 1000 wide

    public PlayerBarView()
    {
        InitializeComponent();
        Columns.SizeChanged += (_, e) =>
        {
            var wide = e.NewSize.Width >= LabelledFrom;
            LyricsLabel.IsVisible = wide;
            Columns.ColumnDefinitions[2].MinWidth = wide ? 456 : 420; // all the buttons with the speed button on
        };
    }

    // Filled when pressed, like the menus of the pages: the playlists as they are then.
    private void OnAddToPlaylist(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PlayerViewModel { CurrentTrack: { } track }
            || this.FindAncestorOfType<MainView>()?.DataContext is not MainViewModel { PlaylistActions: { } actions })
            return;

        var menu = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedLeft };
        foreach (var item in PlaylistMenu.Items([track], actions)) menu.Items.Add(item);
        var pin = new MenuItem { Header = Loc.Get("Smart_PinTo") };
        PlaylistMenu.FillPins(pin, [track], actions);
        if (pin.IsVisible)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(pin);
        }

        menu.ShowAt(AddButton);
    }
}