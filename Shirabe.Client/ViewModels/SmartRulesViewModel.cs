using System.Collections.ObjectModel;
using System.Globalization;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Shirabe.Client.Converters;
using Shirabe.Client.Localization;
using Shirabe.Core.Library;
using Shirabe.Core.Playlists;
using Shirabe.Metadata;

namespace Shirabe.Client.ViewModels;

/// <summary>An entry of a list to pick from.</summary>
public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>What a rule tests: a built-in field, or a custom one by its key.</summary>
public sealed record RuleSubject(RuleField Field, FieldDefinition? Definition = null, string? Key = null);

/// <summary>The rules part of the smart playlist dialog.</summary>
public partial class SmartRulesViewModel : ViewModelBase
{
    private const int NoLimit = 0, CountLimit = 1, MinuteLimit = 2, HourLimit = 3;

    private readonly SmartPreview _preview;
    private bool _loading;

    /// <param name="rules">What is being edited; null starts a new smart playlist.</param>
    public SmartRulesViewModel(SmartPreview preview, SmartRules? rules = null)
    {
        _preview = preview;
        CanUsePresets = rules is null;
        Subjects =
        [
            .. Enum.GetValues<RuleField>().Where(f => f != RuleField.Custom)
                .Select(f => new Choice<RuleSubject>(new RuleSubject(f), Loc.Get($"Smart_Field_{f}"))),
            .. preview.Definitions.Select(d => new Choice<RuleSubject>(new RuleSubject(RuleField.Custom, d, d.Key),
                d.Label ?? d.Key)),
        ];
        Sorts = [.. Enum.GetValues<SmartSort>().Select(s => new Choice<SmartSort>(s, Loc.Get($"Smart_Sort_{s}")))];
        Limits =
        [
            Loc.Get("Smart_LimitNone"), Loc.Get("Smart_LimitSongs"), Loc.Get("Smart_LimitMinutes"),
            Loc.Get("Smart_LimitHours"),
        ];
        SelectedSort = Sorts[0];
        LimitText = "25";

        Load(rules ?? new SmartRules(true, [new SmartRuleGroup(true, [new SmartRule(RuleField.Title,
            RuleOperator.Contains, "")])]));
    }

    public IReadOnlyList<Choice<RuleSubject>> Subjects { get; }

    public IReadOnlyList<Choice<SmartSort>> Sorts { get; }

    public IReadOnlyList<string> Limits { get; }

    public ObservableCollection<SmartGroupViewModel> Groups { get; } = [];

    public bool CanUsePresets { get; }

    /// <summary>With one group there is nothing to combine.</summary>
    public bool HasSeveralGroups => Groups.Count > 1;

    /// <summary>0: every group must match; 1: any.</summary>
    [ObservableProperty] public partial int MatchIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSortDescending))]
    public partial Choice<SmartSort> SelectedSort { get; set; }

    [ObservableProperty] public partial bool Descending { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLimit))]
    public partial int LimitIndex { get; set; }

    [ObservableProperty] public partial string LimitText { get; set; }

    [ObservableProperty] public partial string PreviewText { get; private set; } = "";

    public bool CanSortDescending => SelectedSort.Value != SmartSort.Random;

    public bool HasLimit => LimitIndex != NoLimit;

    /// <summary>A preset was filled in; carries the name it suggests.</summary>
    public event EventHandler<string>? PresetChosen;

    public SmartRules Build()
    {
        var amount = double.TryParse(LimitText, NumberStyles.Float, CultureInfo.CurrentCulture, out var n)
                     && n is > 0 and <= 1_000_000
            ? n
            : (double?)null;
        return new SmartRules(MatchIndex == 0,
            [
                .. Groups.Where(g => g.Rules.Count > 0)
                    .Select(g => new SmartRuleGroup(g.MatchIndex == 0, [.. g.Rules.Select(r => r.Build())])),
            ],
            SelectedSort.Value, Descending && CanSortDescending,
            LimitIndex == CountLimit && amount is { } count ? Math.Max(1, (int)count) : null,
            amount is { } length && LimitIndex is MinuteLimit or HourLimit
                ? LimitIndex == HourLimit ? TimeSpan.FromHours(length) : TimeSpan.FromMinutes(length)
                : null);
    }

    [RelayCommand]
    private void AddGroup()
    {
        var group = new SmartGroupViewModel(this);
        Groups.Add(group);
        group.AddRuleCommand.Execute(null);
        OnPropertyChanged(nameof(HasSeveralGroups));
    }

    internal void Remove(SmartGroupViewModel group)
    {
        Groups.Remove(group);
        OnPropertyChanged(nameof(HasSeveralGroups));
        Changed();
    }

    [RelayCommand]
    private void RecentlyAdded() => Preset("Smart_PresetAdded", new SmartRules(true,
    [
        new SmartRuleGroup(true, [new SmartRule(RuleField.Added, RuleOperator.InLast, "30")]),
    ], SmartSort.Added, true));

    [RelayCommand]
    private void MostPlayed() =>
        Preset("Smart_PresetMostPlayed", new SmartRules(true,
            [new SmartRuleGroup(true, [new SmartRule(RuleField.PlayCount, RuleOperator.More, "0")])],
            SmartSort.PlayCount, true, 25));

    [RelayCommand]
    private void NeverPlayed() => Preset("Smart_PresetNeverPlayed", new SmartRules(true,
        [new SmartRuleGroup(true, [new SmartRule(RuleField.PlayCount, RuleOperator.Is, "0")])]));

    private void Preset(string nameKey, SmartRules rules)
    {
        Load(rules);
        PresetChosen?.Invoke(this, Loc.Get(nameKey));
    }

    private void Load(SmartRules rules)
    {
        _loading = true;
        Groups.Clear();
        foreach (var group in rules.Groups)
        {
            var groupModel = new SmartGroupViewModel(this) { MatchIndex = group.MatchAll ? 0 : 1 };
            foreach (var rule in group.Rules) groupModel.Rules.Add(new SmartRuleViewModel(groupModel, this, rule));
            Groups.Add(groupModel);
        }

        MatchIndex = rules.MatchAll ? 0 : 1;
        SelectedSort = Sorts.First(s => s.Value == rules.Sort);
        Descending = rules.Descending;
        if (rules.MaxCount is { } count)
        {
            LimitIndex = CountLimit;
            LimitText = count.ToString(CultureInfo.CurrentCulture);
        }
        else if (rules.MaxDuration is { } duration)
        {
            var hours = duration.Ticks % TimeSpan.TicksPerHour == 0;
            LimitIndex = hours ? HourLimit : MinuteLimit;
            LimitText = (hours ? duration.TotalHours : duration.TotalMinutes).ToString(CultureInfo.CurrentCulture);
        }
        else
        {
            LimitIndex = NoLimit;
        }

        _loading = false;
        OnPropertyChanged(nameof(HasSeveralGroups));
        Changed();
    }

    // shortcut: matched on the UI thread at every change; move it off if typing lags on a very large library.
    internal void Changed()
    {
        if (_loading) return;

        var songs = _preview.Songs(Build());
        var length = songs.Aggregate(TimeSpan.Zero, (sum, s) => sum + (s.Duration ?? TimeSpan.Zero));
        PreviewText = $"{Loc.Get("Albums_SongCount", songs.Count)} \u00b7 {TimeSpanTextConverter.Format(length)}";
    }

    partial void OnMatchIndexChanged(int value) => Changed();

    partial void OnSelectedSortChanged(Choice<SmartSort> value) => Changed();

    partial void OnDescendingChanged(bool value) => Changed();

    partial void OnLimitIndexChanged(int value) => Changed();

    partial void OnLimitTextChanged(string value) => Changed();
}

public partial class SmartGroupViewModel(SmartRulesViewModel owner) : ViewModelBase
{
    public ObservableCollection<SmartRuleViewModel> Rules { get; } = [];

    /// <summary>0: every rule must match; 1: any.</summary>
    [ObservableProperty] public partial int MatchIndex { get; set; }

    [RelayCommand]
    private void AddRule()
    {
        Rules.Add(new SmartRuleViewModel(this, owner,
            new SmartRule(RuleField.Title, RuleOperator.Contains, "")));
        owner.Changed();
    }

    [RelayCommand]
    private void Remove() => owner.Remove(this);

    internal void Remove(SmartRuleViewModel rule)
    {
        Rules.Remove(rule);
        owner.Changed();
    }

    partial void OnMatchIndexChanged(int value) => owner.Changed();
}

/// <summary>
/// One rule. Until the person changes it, it is kept exactly as stored, so that a rule whose field is gone is not lost.
/// </summary>
public partial class SmartRuleViewModel : ViewModelBase
{
    private readonly SmartGroupViewModel _group;
    private readonly SmartRulesViewModel _owner;
    private SmartRule? _stored;
    private bool _ready;

    public SmartRuleViewModel(SmartGroupViewModel group, SmartRulesViewModel owner, SmartRule rule)
    {
        _group = group;
        _owner = owner;
        var subject = owner.Subjects.FirstOrDefault(s => s.Value.Field == rule.Field && s.Value.Key == rule.Key)
                      ?? new Choice<RuleSubject>(new RuleSubject(rule.Field, Key: rule.Key),
                          Loc.Get("Smart_MissingField", rule.Key ?? ""));
        Subjects = owner.Subjects.Contains(subject) ? owner.Subjects : [.. owner.Subjects, subject];
        SelectedSubject = subject;
        Operators = OperatorsFor(subject.Value);
        SelectedOperator = Operators.FirstOrDefault(o => o.Value == rule.Operator);
        Value = Shown(rule.Value);
        SecondValue = Shown(rule.SecondValue);
        BoolIndex = bool.TryParse(rule.Value, out var on) && !on ? 1 : 0;
        _stored = rule;
        Check();
        _ready = true;
    }

    public IReadOnlyList<Choice<RuleSubject>> Subjects { get; }

    [ObservableProperty] public partial Choice<RuleSubject> SelectedSubject { get; set; }

    [ObservableProperty] public partial IReadOnlyList<Choice<RuleOperator>> Operators { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSecond), nameof(Placeholder))]
    public partial Choice<RuleOperator>? SelectedOperator { get; set; }

    [ObservableProperty] public partial string Value { get; set; } = "";

    [ObservableProperty] public partial string SecondValue { get; set; } = "";

    /// <summary>For a yes/no field. 0: yes.</summary>
    [ObservableProperty] public partial int BoolIndex { get; set; }

    [ObservableProperty] public partial bool IsBroken { get; private set; }

    public bool IsBool => SelectedSubject.Value.Definition is { Type: FieldType.Boolean, Multiple: false };

    public bool IsText => !IsBool;

    public bool ShowSecond => SelectedOperator?.Value == RuleOperator.Between;

    public string Placeholder => SelectedOperator?.Value switch
    {
        RuleOperator.InLast or RuleOperator.NotInLast => Loc.Get("Smart_Days"),
        RuleOperator.Before or RuleOperator.After => "yyyy-mm-dd",
        _ => SelectedSubject.Value.Field == RuleField.Duration ? "m:ss" : "",
    };

    public SmartRule Build()
    {
        if (_stored is not null) return _stored;

        var subject = SelectedSubject.Value;
        var op = SelectedOperator?.Value ?? RuleOperator.Is;
        return new SmartRule(subject.Field, op, IsBool ? BoolIndex == 0 ? "true" : "false" : Stored(Value),
            op == RuleOperator.Between ? Stored(SecondValue) : null, subject.Key);
    }

    [RelayCommand]
    private void Remove() => _group.Remove(this);

    private static IReadOnlyList<Choice<RuleOperator>> OperatorsFor(RuleSubject subject)
    {
        // A field that is gone has no type, so there is nothing to offer.
        if (subject is { Field: RuleField.Custom, Definition: null }) return [];

        var list = subject.Definition is { Multiple: true };
        return
        [
            .. SmartPlaylist.OperatorsFor(subject.Field, subject.Definition).Select(op =>
                new Choice<RuleOperator>(op, Loc.Get(list
                    ? op == RuleOperator.Is ? "Smart_Op_Has" : "Smart_Op_HasNot"
                    : $"Smart_Op_{op}"))),
        ];
    }

    // Numbers are typed the person's way and stored the invariant way; a length is typed as m:ss or as minutes.
    private string Stored(string text)
    {
        text = text.Trim();
        if (SelectedSubject.Value.Field == RuleField.Duration)
        {
            var parts = text.Split(':');
            if (parts.Length <= 3 && parts.All(p => int.TryParse(p, NumberStyles.None, null, out _)))
            {
                var total = parts.Aggregate(0L, (sum, p) => (sum * 60) + int.Parse(p, CultureInfo.InvariantCulture));
                return (parts.Length == 1 ? total * 60 : total).ToString(CultureInfo.InvariantCulture);
            }

            return text.Length == 0 ? "" : "?"; // unreadable: the rule is marked
        }

        return IsNumber && double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var n)
            ? n.ToString(CultureInfo.InvariantCulture)
            : text;
    }

    private string Shown(string? stored)
    {
        if (stored is null) return "";
        if (!double.TryParse(stored, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return stored;
        if (SelectedSubject.Value.Field == RuleField.Duration)
            return $"{(long)n / 60}:{(long)n % 60:00}";

        return IsNumber ? n.ToString(CultureInfo.CurrentCulture) : stored;
    }

    private bool IsNumber => SelectedSubject.Value is
    { Field: RuleField.Year or RuleField.PlayCount } or { Definition.Type: FieldType.Number };

    private void Check() => IsBroken = SmartPlaylist.IsBroken(Build(),
        _owner.Subjects.Where(s => s.Value.Definition is not null)
            .ToDictionary(s => s.Value.Key!, s => s.Value.Definition!));

    // The person changed something: the rule is no longer the stored one.
    private void Edited()
    {
        if (!_ready) return;

        _stored = null;
        Check();
        _owner.Changed();
    }

    partial void OnSelectedSubjectChanged(Choice<RuleSubject> value)
    {
        if (!_ready) return;

        var chosen = SelectedOperator?.Value;
        _ready = false;
        Operators = OperatorsFor(value.Value);
        SelectedOperator = Operators.FirstOrDefault(o => o.Value == chosen) ?? Operators.FirstOrDefault();
        _ready = true;
        OnPropertyChanged(nameof(IsBool));
        OnPropertyChanged(nameof(IsText));
        OnPropertyChanged(nameof(Placeholder));
        Edited();
    }

    partial void OnSelectedOperatorChanged(Choice<RuleOperator>? value) => Edited();

    partial void OnValueChanged(string value) => Edited();

    partial void OnSecondValueChanged(string value) => Edited();

    partial void OnBoolIndexChanged(int value) => Edited();
}
