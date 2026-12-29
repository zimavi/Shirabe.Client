using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Playlists;
using Shirabe.Metadata;

using Xunit;

namespace Shirabe.Tests;

public class SmartRulesViewModelTests
{
    private static SmartPreview Preview(params FieldDefinition[] definitions) => new(definitions, _ => []);

    [Fact]
    public void Untouched_rules_come_back_exactly_even_when_their_field_is_gone_or_has_changed()
    {
        var rules = new SmartRules(false,
        [
            new SmartRuleGroup(false,
            [
                new SmartRule(RuleField.Custom, RuleOperator.Contains, "calm", Key: "local:gone"),
                new SmartRule(RuleField.Custom, RuleOperator.Contains, "x", Key: "local:number"),
                new SmartRule(RuleField.Duration, RuleOperator.Between, "90", "200"),
                new SmartRule(RuleField.Year, RuleOperator.Is, "1999"),
            ]),
        ], SmartSort.Added, true, null, TimeSpan.FromMinutes(90));

        var editor = new SmartRulesViewModel(Preview(new FieldDefinition("local:number", FieldType.Number)), rules);

        Assert.Equal(rules.ToJson(), editor.Build().ToJson());
        Assert.Equal([true, true, false, false], editor.Groups[0].Rules.Select(r => r.IsBroken));
        Assert.Equal("1:30", editor.Groups[0].Rules[2].Value);
    }

    [Fact]
    public void Typed_values_are_stored_the_invariant_way_and_changing_the_field_keeps_a_fitting_condition()
    {
        var editor = new SmartRulesViewModel(Preview());
        var rule = editor.Groups[0].Rules[0];
        Assert.True(rule.IsBroken); // nothing typed yet

        rule.SelectedSubject = rule.Subjects.Single(s => s.Value.Field == RuleField.Duration);
        rule.Value = "4";

        Assert.False(rule.IsBroken);
        Assert.Equal(new SmartRule(RuleField.Duration, RuleOperator.Is, "240"), rule.Build());
        rule.Value = "1:02:03";
        Assert.Equal("3723", rule.Build().Value);
    }

    [Fact]
    public async Task Saving_the_dialog_creates_a_smart_playlist_with_the_presets_rules_and_name()
    {
        var store = new FakePlaylistStore();
        var editor = new PlaylistEditorViewModel(store, smart: new SmartRulesViewModel(Preview()));

        editor.Smart!.MostPlayedCommand.Execute(null);
        await editor.SaveCommand.ExecuteAsync(null);

        var (id, rules) = Assert.Single(store.Rules);
        Assert.Equal((SmartSort.PlayCount, true, 25), (rules.Sort, rules.Descending, rules.MaxCount));
        Assert.Equal("Most played", (await store.GetPlaylistAsync(id, TestContext.Current.CancellationToken))!.Summary.Name);
    }
}
