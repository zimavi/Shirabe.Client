using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Localization;
using Shirabe.Client.Services;
using Shirabe.PluginHost;
using Shirabe.Plugins;

namespace Shirabe.Client.ViewModels;

/// <summary>One setting a plugin declared, drawn by Shirabe. The view picks its template from the type of the view model.</summary>
public abstract partial class SettingFieldViewModel(SettingField field, PluginCardViewModel card) : ObservableObject
{
    protected PluginCardViewModel Card { get; } = card;

    public SettingField Field { get; } = field;

    public string Label => Field.Label;

    public string? Description => Field.Description;

    public bool HasDescription => !string.IsNullOrWhiteSpace(Field.Description);

    /// <summary>Why the last change was refused or failed, in the user's language.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    public bool HasError => Error is not null;

    internal static SettingFieldViewModel Create(SettingField field, PluginCardViewModel card) => field.Kind switch
    {
        SettingKind.Bool => new BoolFieldViewModel(field, card),
        SettingKind.Choice => new ChoiceFieldViewModel(field, card),
        SettingKind.Button => new ButtonFieldViewModel(field, card),
        _ => new TextFieldViewModel(field, card),
    };

    /// <summary>Takes in what the manager knows now (the stored value).</summary>
    internal abstract void Update(PluginInfo info);

    protected static string? StoredValue(PluginInfo info, SettingField field) =>
        info.Values.TryGetValue(field.Key, out var value) ? value : field.Default;

    /// <summary>Runs a change and turns a refusal into <see cref="Error"/>.</summary>
    protected async Task ApplyAsync(Func<Task> change)
    {
        Error = null;
        try
        {
            await change();
        }
        catch (ArgumentException)
        {
            Error = Loc.Get("Plugins_InvalidValue");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException
                                       or SecretStoreException)
        {
            Error = Loc.Get("Plugins_SettingFailed");
        }
    }
}

/// <summary>A text, a number, a secret or a server address: typed, then saved.</summary>
public sealed partial class TextFieldViewModel : SettingFieldViewModel
{
    private string? _stored;

    internal TextFieldViewModel(SettingField field, PluginCardViewModel card) : base(field, card)
    {
        Text = field.Kind == SettingKind.Secret ? "" : field.Default ?? "";
        _stored = Text;
    }

    public bool IsSecret => Field.Kind == SettingKind.Secret;

    public bool IsServerAddress => Field.Kind == SettingKind.ServerAddress;

    /// <summary>What the user is typing. For a secret it starts empty and a saved value is never shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    public partial string Text { get; set; }

    /// <summary>A secret has a saved value (the box is empty, the placeholder says so).</summary>
    [ObservableProperty] public partial bool HasSavedSecret { get; set; }

    public bool IsDirty => Text != _stored;

    /// <summary>An <c>http://</c> address was typed: the warning waits for an answer before it is saved.</summary>
    [ObservableProperty] public partial bool IsWarningAboutHttp { get; set; }

    public string PlainHttpText => Loc.Get("Plugins_PlainHttpText", PlainHost ?? "");

    private string? PlainHost => Uri.TryCreate(Text.Trim(), UriKind.Absolute, out var uri) ? uri.IdnHost : null;

    internal override void Update(PluginInfo info)
    {
        if (IsSecret)
        {
            HasSavedSecret = info.SecretNames.Contains(Field.Key);
            return;
        }

        var stored = StoredValue(info, Field) ?? "";
        var wasClean = !IsDirty;
        _stored = stored;
        if (wasClean) Text = stored;
        OnPropertyChanged(nameof(IsDirty));
    }

    [RelayCommand]
    private Task SaveAsync()
    {
        var value = Text.Trim();
        if (IsServerAddress && value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            OnPropertyChanged(nameof(PlainHttpText));
            IsWarningAboutHttp = true;
            return Task.CompletedTask;
        }

        return SaveValueAsync(value, plainHttp: false);
    }

    [RelayCommand]
    private Task AcceptPlainHttpAsync()
    {
        IsWarningAboutHttp = false;
        return SaveValueAsync(Text.Trim(), plainHttp: true);
    }

    [RelayCommand]
    private void CancelPlainHttp() => IsWarningAboutHttp = false;

    [RelayCommand]
    private Task ResetAsync() => IsSecret ? SaveValueAsync("", plainHttp: false) : SaveValueAsync(null, plainHttp: false);

    private Task SaveValueAsync(string? value, bool plainHttp) => ApplyAsync(async () =>
    {
        var manager = Card.Page.Manager;
        // An empty text is no value: the setting goes back to its default (a secret is deleted).
        await manager.SetSettingAsync(Card.Id, Field.Key, IsSecret ? value : string.IsNullOrEmpty(value) ? null : value);
        if (plainHttp && value is not null) manager.AllowPlainHttp(Card.Id, new Uri(value).IdnHost);
        if (IsSecret) Text = ""; // the value is not kept on screen
    });
}

/// <summary>A switch, saved at once.</summary>
public sealed partial class BoolFieldViewModel : SettingFieldViewModel
{
    private bool _updating;

    internal BoolFieldViewModel(SettingField field, PluginCardViewModel card) : base(field, card)
    {
        _updating = true; // showing the default is not a change the user made
        IsOn = field.Default == "true";
        _updating = false;
    }

    [ObservableProperty] public partial bool IsOn { get; set; }

    partial void OnIsOnChanged(bool value)
    {
        if (_updating) return;

        _ = ApplyAsync(() => Card.Page.Manager.SetSettingAsync(Card.Id, Field.Key, value ? "true" : "false"));
    }

    internal override void Update(PluginInfo info)
    {
        _updating = true;
        IsOn = StoredValue(info, Field) == "true";
        _updating = false;
    }
}

/// <summary>One of a few options, saved at once.</summary>
public sealed partial class ChoiceFieldViewModel : SettingFieldViewModel
{
    private bool _updating;

    internal ChoiceFieldViewModel(SettingField field, PluginCardViewModel card) : base(field, card)
    {
        Options = [.. field.Choices!];
        _updating = true;
        Selected = Options.FirstOrDefault(c => c.Id == field.Default);
        _updating = false;
    }

    public IReadOnlyList<SettingChoice> Options { get; }

    [ObservableProperty] public partial SettingChoice? Selected { get; set; }

    partial void OnSelectedChanged(SettingChoice? value)
    {
        if (_updating || value is null) return;

        _ = ApplyAsync(() => Card.Page.Manager.SetSettingAsync(Card.Id, Field.Key, value.Id));
    }

    internal override void Update(PluginInfo info)
    {
        _updating = true;
        var id = StoredValue(info, Field);
        Selected = Options.FirstOrDefault(c => c.Id == id);
        _updating = false;
    }
}

/// <summary>A button; the plugin is told when it is pressed.</summary>
public sealed partial class ButtonFieldViewModel(SettingField field, PluginCardViewModel card) : SettingFieldViewModel(field, card)
{
    internal override void Update(PluginInfo info)
    {
    }

    [RelayCommand]
    private Task PressAsync() => ApplyAsync(() =>
    {
        Card.Page.Manager.PressButton(Card.Id, Field.Key);
        return Task.CompletedTask;
    });
}