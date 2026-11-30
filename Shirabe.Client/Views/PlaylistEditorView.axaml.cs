using Avalonia.Controls;
using Avalonia.Input;

using Shirabe.Client.ViewModels;

namespace Shirabe.Client.Views;

public partial class PlaylistEditorView : UserControl
{
    public PlaylistEditorView()
    {
        InitializeComponent();
        // Typing and Escape work at once.
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || DataContext is not PlaylistEditorViewModel dialog) return;

        // Enter in the name box saves; on a button it presses that button, which handles it before this.
        var command = e.Key switch
        {
            Key.Escape => dialog.CancelCommand,
            Key.Enter => (System.Windows.Input.ICommand)dialog.SaveCommand,
            _ => null,
        };
        if (command is null) return;

        if (command.CanExecute(null)) command.Execute(null);
        e.Handled = true;
    }
}