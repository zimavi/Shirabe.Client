using Avalonia.Controls;
using Avalonia.Input;

using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class ExcludedSongsView : UserControl
{
    public ExcludedSongsView()
    {
        InitializeComponent();
        Loaded += (_, _) => CloseButton.Focus(); // so that Escape works at once
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || DataContext is not ExcludedSongsViewModel dialog) return;

        dialog.CancelCommand.Execute(null);
        e.Handled = true;
    }
}
