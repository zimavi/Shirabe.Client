using CommunityToolkit.Mvvm.Input;

namespace Shirabe.Client.ViewModels;

/// <summary>A yes-or-no question over the shell. Escape is "no". Texts are given already translated.</summary>
public sealed partial class ConfirmViewModel(string title, string message, string acceptText, string declineText)
    : DialogViewModel
{
    public string Title { get; } = title;

    public string Message { get; } = message;

    public string AcceptText { get; } = acceptText;

    public string DeclineText { get; } = declineText;

    public bool Accepted { get; private set; }

    [RelayCommand]
    private void Accept()
    {
        Accepted = true;
        Close();
    }

    /// <summary>The question no longer matters: closes without an answer.</summary>
    public void Withdraw()
    {
        Withdrawn = true;
        Close();
    }

    public bool Withdrawn { get; private set; }
}