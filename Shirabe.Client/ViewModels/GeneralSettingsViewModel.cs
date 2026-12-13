using System.Globalization;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.Core.Library;

namespace Shirabe.Client.ViewModels;

public sealed partial class GeneralSettingsViewModel : SettingsPageViewModel
{
    public GeneralSettingsViewModel(AppSettings settings) : base("General_Title", "General_Description",
        "Icon.Settings.General")
    {
        Settings = settings;
        Languages = [new LanguageOption(""), .. Loc.Available.Select(culture => new LanguageOption(culture.Name))];
        // shortcut: never unsubscribed, fine while the settings pages live as long as the app
        Loc.Instance.LanguageChanged += (_, _) => OnUiThread(() =>
        {
            foreach (var language in Languages) language.Refresh();
            OnPropertyChanged(nameof(IsMachineTranslated));
        });
    }

    public string CrowdinUrl => "https://crowdin.com/project/shirabe";

    /// <summary>Whether the language on screen (with "System default", the one it resolved to) is machine translation.</summary>
    public bool IsMachineTranslated => Loc.IsMachineTranslated(Loc.Instance.InUse);

    public AppSettings Settings { get; }

    /// <summary>The listening history, to clear it; null when there is no library to keep one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHistory))]
    public partial IPlayHistory? History { get; set; }

    public bool HasHistory => History is not null;

    [ObservableProperty]
    public partial bool IsConfirmingClear { get; set; }

    /// <summary>How the last clearing went, or null before one.</summary>
    [ObservableProperty]
    public partial string? ClearResult { get; private set; }

    [RelayCommand]
    private void AskClear()
    {
        ClearResult = null;
        IsConfirmingClear = true;
    }

    [RelayCommand]
    private void CancelClear() => IsConfirmingClear = false;

    [RelayCommand]
    private async Task ConfirmClearAsync()
    {
        IsConfirmingClear = false;
        if (History is not { } history) return;

        try
        {
            await Task.Run(() => history.ClearAsync()); // rewrites the database: not on the UI thread
            ClearResult = Loc.Get("General_HistoryCleared");
        }
        catch (Exception ex) when (ex is SqliteException or DbUpdateException or IOException
                                       or UnauthorizedAccessException)
        {
            ClearResult = Loc.Get("General_ClearHistoryFailed", ex.Message);
        }
    }

    /// <summary>The library's scanner, for the folders it remembers; null when there is no library.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScanner))]
    public partial IFolderScanner? Scanner { get; set; }

    public bool HasScanner => Scanner is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoFolders))]
    public partial IReadOnlyList<string> Folders { get; private set; } = [];

    public bool HasNoFolders => Folders.Count == 0;

    [ObservableProperty] public partial string? FolderError { get; private set; }

    /// <summary>The person asked for a folder to be scanned again. The shell does it, where the progress shows.</summary>
    public event EventHandler<string>? RescanRequested;

    /// <summary>Reads the folder list again; the shell asks when Settings opens.</summary>
    public Task LoadFoldersAsync() => ChangeFoldersAsync(_ => Task.CompletedTask);

    [RelayCommand]
    private void Rescan(string folder) => RescanRequested?.Invoke(this, folder);

    [RelayCommand]
    private Task RemoveFolderAsync(string folder) => ChangeFoldersAsync(scanner => scanner.ForgetFolderAsync(folder));

    private async Task ChangeFoldersAsync(Func<IFolderScanner, Task> change)
    {
        if (Scanner is not { } scanner) return;

        try
        {
            await change(scanner);
            Folders = await scanner.GetFoldersAsync();
            FolderError = null;
        }
        catch (Exception ex) when (ex is SqliteException or DbUpdateException or IOException
                                       or UnauthorizedAccessException)
        {
            FolderError = Loc.Get("General_FoldersFailed", ex.Message);
        }
    }

    /// <summary>"System default" first, then every language the app ships with.</summary>
    public IReadOnlyList<LanguageOption> Languages { get; }

    public LanguageOption SelectedLanguage
    {
        get => Languages.FirstOrDefault(language => language.Tag == Settings.Language) ?? Languages[0];
        set
        {
            if (value is not null) Settings.Language = value.Tag; // null comes from the combo box being reset
        }
    }
}

/// <summary>One entry of the language list. An empty tag means "follow the system".</summary>
public sealed class LanguageOption(string tag) : ObservableObject
{
    public string Tag { get; } = tag;

    // Languages are named in themselves so a user who cannot read the current one can still find theirs.
    public string Name => Tag.Length == 0 ? Loc.Get("Language_System") : Describe(CultureInfo.GetCultureInfo(Tag));

    public void Refresh() => OnPropertyChanged(nameof(Name));

    // English is the source, so it has no percentage.
    private static string Describe(CultureInfo culture) => culture.Name == "en"
        ? NativeName(culture)
        : $"{NativeName(culture)} · {Loc.Completeness(culture)}%";

    private static string NativeName(CultureInfo culture) =>
        culture.TextInfo.ToUpper(culture.NativeName[..1]) + culture.NativeName[1..];
}