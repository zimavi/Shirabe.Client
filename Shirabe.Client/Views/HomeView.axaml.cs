using Avalonia.Controls;
using Avalonia.Threading;

using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
        Sections.SizeChanged += Fit;
        AllScroll.SizeChanged += Fit;

        // The button that was pressed disappears, so the keyboard focus is moved along.
        AllAdded.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && IsLoaded)
                Dispatcher.UIThread.Post(() => (AllAdded.IsVisible ? AllBack : ViewAll).Focus());
        };
    }

    private void Fit(object? sender, SizeChangedEventArgs e)
    {
        if (DataContext is HomeViewModel viewModel && e.NewSize.Width > 0) viewModel.FitGrid(e.NewSize.Width);
    }
}