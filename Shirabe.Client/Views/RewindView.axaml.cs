using Avalonia.Controls;
using Avalonia.Threading;

namespace Shirabe.Client.Views;

public partial class RewindView : UserControl
{
    public RewindView()
    {
        InitializeComponent();
        // The focus was in the slides that just closed: give it back.
        Page.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsEnabledProperty && Page.IsEnabled && IsLoaded)
                Dispatcher.UIThread.Post(() => PlayStory.Focus());
        };
    }
}