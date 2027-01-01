using Avalonia.Controls;
using Avalonia.Input;

using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class ConfirmView : UserControl
{
    public ConfirmView()
    {
        InitializeComponent();
        // The safe answer has the focus, so that a stray Enter lets nobody in.
        Loaded += (_, _) => DeclineButton.Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || DataContext is not ConfirmViewModel dialog) return;

        dialog.CancelCommand.Execute(null);
        e.Handled = true;
    }
}