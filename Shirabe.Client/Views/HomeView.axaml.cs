using Avalonia.Controls;

using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
        Sections.SizeChanged += (_, e) =>
        {
            if (DataContext is HomeViewModel viewModel && e.NewSize.Width > 0) viewModel.FitGrid(e.NewSize.Width);
        };
    }
}