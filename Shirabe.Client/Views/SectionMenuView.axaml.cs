using Avalonia.Controls;
using Avalonia.Interactivity;

using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class SectionMenuView : UserControl
{
    public SectionMenuView()
    {
        InitializeComponent();
    }

    // Enter applies the times too (a key binding in the XAML); leaving a box is the other way people finish typing.
    private void OnTimeLostFocus(object? sender, RoutedEventArgs e) =>
        (DataContext as PlayerViewModel)?.ApplySectionTimesCommand.Execute(null);
}