using CommunityToolkit.Mvvm.Input;

namespace Shirabe.Client.ViewModels;

/// <summary>A dialog shown over the whole shell (see <see cref="MainViewModel.Dialog"/>).</summary>
public abstract partial class DialogViewModel : ViewModelBase
{
    /// <summary>The dialog is done.</summary>
    public event EventHandler? Closed;

    /// <summary>Escape, and the dialog's own button for leaving it.</summary>
    [RelayCommand]
    protected virtual void Cancel() => Close();

    protected void Close() => Closed?.Invoke(this, EventArgs.Empty);
}