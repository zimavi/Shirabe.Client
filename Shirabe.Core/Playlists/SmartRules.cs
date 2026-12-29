using System.Text.Json;
using System.Text.Json.Serialization;

using Shirabe.Metadata;

namespace Shirabe.Core.Playlists;

public enum RuleField { Title, Artist, Album, Year, Duration, Added, PlayCount, LastPlayed, Custom }

/// <summary>For a field with a list of values, Is and IsNot mean "has" and "does not have".</summary>
public enum RuleOperator { Is, IsNot, Contains, NotContains, Less, More, Between, InLast, NotInLast, Before, After }

public enum SmartSort { Title, Artist, Album, Year, Duration, Added, PlayCount, LastPlayed, Random }

/// <param name="Value">
/// Written the invariant way: a number, seconds for a duration, days for InLast and NotInLast, yyyy-MM-dd for Before and
/// After, true or false.
/// </param>
/// <param name="SecondValue">The other end of Between.</param>
/// <param name="Key">The custom field, for <see cref="RuleField.Custom"/>.</param>
public sealed record SmartRule(RuleField Field, RuleOperator Operator, string Value, string? SecondValue = null,
    string? Key = null);

public sealed record SmartRuleGroup(bool MatchAll, IReadOnlyList<SmartRule> Rules);

/// <summary>What a smart playlist holds: groups of rules, an order and an optional limit.</summary>
public sealed record SmartRules(
    bool MatchAll,
    IReadOnlyList<SmartRuleGroup> Groups,
    SmartSort Sort = SmartSort.Title,
    bool Descending = false,
    int? MaxCount = null,
    TimeSpan? MaxDuration = null)
{
    private const int Version = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public string ToJson() => JsonSerializer.Serialize(new Stored(Version, this), Options);

    /// <exception cref="InvalidDataException">Not rules, or written by a newer version of the app.</exception>
    public static SmartRules FromJson(string json)
    {
        try
        {
            var stored = JsonSerializer.Deserialize<Stored>(json, Options);
            return stored is { Version: Version } ? stored.Rules
                : throw new InvalidDataException("These rules were written by another version of Shirabe.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException("The rules of the smart playlist cannot be read.", e);
        }
    }

    private sealed record Stored(int Version, SmartRules Rules);
}
