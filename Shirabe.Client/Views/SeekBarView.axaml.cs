using Avalonia.Controls;

using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class SeekBarView : UserControl
{
    public SeekBarView()
    {
        InitializeComponent();
        // Moving an end keeps the section on or off as it was; one drawn new is on.
        SectionBar.Committed += (_, range) =>
        {
            if (DataContext is PlayerViewModel player)
                _ = player.SetSectionAsync(range.Start, range.End, range.IsNew || (player.Section?.Enabled ?? true));
        };
    }
}