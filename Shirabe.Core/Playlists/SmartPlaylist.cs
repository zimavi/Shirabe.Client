using System.Globalization;
using System.Text.Json;

using Shirabe.Core.Library;
using Shirabe.Metadata;

namespace Shirabe.Core.Playlists;

/// <summary>A song of the library with everything a rule can test.</summary>
/// <param name="Fields">The person's custom fields of this song, by key.</param>
public sealed record SmartSong(
    TrackSummary Track,
    int? Year = null,
    int PlayCount = 0,
    DateTimeOffset? LastPlayed = null,
    IReadOnlyDictionary<string, JsonElement>? Fields = null,
    bool IsAvailable = true);

/// <summary>Which songs a smart playlist holds right now.</summary>
public static class SmartPlaylist
{
    /// <param name="library">Every song, those with missing files included.</param>
    /// <param name="definitions">The custom fields that exist.</param>
    /// <param name="pinned">Songs always listed first, in this order.</param>
    /// <param name="excluded">Songs never listed, pinned or not.</param>
    /// <param name="now">With the person's offset from UTC, which decides what day a time falls on.</param>
    /// <param name="seed">Tells random playlists apart; the order also changes with every start of the app.</param>
    public static IReadOnlyList<SmartSong> Songs(SmartRules rules, IReadOnlyList<SmartSong> library,
        IReadOnlyList<FieldDefinition> definitions, IReadOnlyList<Guid> pinned, IReadOnlySet<Guid> excluded,
        DateTimeOffset now, int seed = 0)
    {
        var fields = definitions.ToDictionary(d => d.Key);
        var groups = rules.Groups
            .Select(g => (g.MatchAll, Rules: g.Rules.Where(r => !IsBroken(r, fields)).ToList()))
            .Where(g => g.Rules.Count > 0)
            .ToList();
        // Ignoring every rule would select the whole library.
        var nothingLeft = groups.Count == 0 && rules.Groups.Any(g => g.Rules.Count > 0);

        bool Matches(SmartSong song)
        {
            if (groups.Count == 0) return true;

            bool InGroup((bool MatchAll, List<SmartRule> Rules) group) => group.MatchAll
                ? group.Rules.All(r => Test(r, song, fields, now))
                : group.Rules.Any(r => Test(r, song, fields, now));

            return rules.MatchAll ? groups.All(InGroup) : groups.Any(InGroup);
        }

        var byId = library.DistinctBy(s => s.Track.RecordingId).ToDictionary(s => s.Track.RecordingId);
        var result = pinned.Distinct()
            .Where(id => byId.ContainsKey(id) && !excluded.Contains(id))
            .Select(id => byId[id])
            .ToList();
        if (nothingLeft) return result;

        var taken = result.Select(s => s.Track.RecordingId).ToHashSet();
        var matches = byId.Values.Where(s => s.IsAvailable && !taken.Contains(s.Track.RecordingId)
                                             && !excluded.Contains(s.Track.RecordingId) && Matches(s));
        if (rules.MaxDuration is not null) matches = matches.Where(s => s.Track.Duration is not null);

        var total = result.Aggregate(TimeSpan.Zero, (sum, s) => sum + (s.Track.Duration ?? TimeSpan.Zero));
        foreach (var song in Order(matches, rules, seed))
        {
            if (result.Count >= rules.MaxCount) break;

            total += song.Track.Duration ?? TimeSpan.Zero;
            if (total > rules.MaxDuration) break;

            result.Add(song);
        }

        return result;
    }

    /// <summary>
    /// A rule that cannot be tested: its custom field is gone or changed type, the operator does not fit the field, or a
    /// value cannot be read. Such a rule is left out, and the editor marks it.
    /// </summary>
    public static bool IsBroken(SmartRule rule, IReadOnlyDictionary<string, FieldDefinition> definitions)
    {
        FieldDefinition? definition = null;
        if (rule.Field == RuleField.Custom
            && (rule.Key is null || !definitions.TryGetValue(rule.Key, out definition)))
            return true;
        if (!OperatorsFor(rule.Field, definition).Contains(rule.Operator)) return true;

        bool Readable(string? value) => rule.Operator switch
        {
            RuleOperator.InLast or RuleOperator.NotInLast => Number(value) is >= 0 and <= 100_000,
            RuleOperator.Before or RuleOperator.After => Date(value) is not null,
            _ => TypeOf(rule.Field, definition) switch
            {
                FieldType.Number => Number(value) is not null,
                FieldType.Boolean => bool.TryParse(value, out _),
                FieldType.Date => Date(value) is not null,
                _ => !string.IsNullOrEmpty(value),
            },
        };

        return !Readable(rule.Value) || (rule.Operator == RuleOperator.Between && !Readable(rule.SecondValue));
    }

    /// <summary>The operators a field can be tested with.</summary>
    /// <param name="definition">The custom field, for <see cref="RuleField.Custom"/>.</param>
    public static IReadOnlyList<RuleOperator> OperatorsFor(RuleField field, FieldDefinition? definition = null)
    {
        if (definition is { Multiple: true }) return [RuleOperator.Is, RuleOperator.IsNot];

        return TypeOf(field, definition) switch
        {
            FieldType.Number => [RuleOperator.Is, RuleOperator.Less, RuleOperator.More, RuleOperator.Between],
            FieldType.Boolean => [RuleOperator.Is],
            FieldType.Date => [RuleOperator.InLast, RuleOperator.NotInLast, RuleOperator.Before, RuleOperator.After],
            _ => [RuleOperator.Is, RuleOperator.IsNot, RuleOperator.Contains, RuleOperator.NotContains],
        };
    }

    private static FieldType TypeOf(RuleField field, FieldDefinition? definition) => field switch
    {
        RuleField.Title or RuleField.Artist or RuleField.Album => FieldType.Text,
        RuleField.Year or RuleField.Duration or RuleField.PlayCount => FieldType.Number,
        RuleField.Added or RuleField.LastPlayed => FieldType.Date,
        _ => definition?.Type ?? FieldType.Text,
    };

    private static bool Test(SmartRule rule, SmartSong song, Dictionary<string, FieldDefinition> definitions,
        DateTimeOffset now)
    {
        // The negative operators are the opposite of the positive ones, so a song without the value matches them.
        var (positive, negated) = rule.Operator switch
        {
            RuleOperator.IsNot => (RuleOperator.Is, true),
            RuleOperator.NotContains => (RuleOperator.Contains, true),
            RuleOperator.NotInLast => (RuleOperator.InLast, true),
            var other => (other, false),
        };
        var type = TypeOf(rule.Field, rule.Key is null ? null : definitions.GetValueOrDefault(rule.Key));

        return Values(rule, song, now).Any(value => Holds(type, positive, value, rule, now)) != negated;
    }

    // What the song has for the field, written like a rule's value; several for artists and list fields, none when unset.
    private static IEnumerable<string> Values(SmartRule rule, SmartSong song, DateTimeOffset now)
    {
        var track = song.Track;
        IEnumerable<string?> values = rule.Field switch
        {
            RuleField.Title => [track.Title],
            RuleField.Artist => track.Artists.Select(a => a.Name).Prepend(track.Artist),
            RuleField.Album => [track.Album],
            RuleField.Year => [Write(song.Year)],
            RuleField.Duration => [Write(track.Duration is { } d ? Math.Floor(d.TotalSeconds) : null)],
            RuleField.PlayCount => [Write(song.PlayCount)],
            RuleField.Added => [Day(track.AddedAt, now)],
            RuleField.LastPlayed => [Day(song.LastPlayed, now)],
            _ => song.Fields is not null && song.Fields.TryGetValue(rule.Key!, out var json)
                ? json.ValueKind == JsonValueKind.Array ? json.EnumerateArray().Select(Text) : [Text(json)]
                : [],
        };

        return values.OfType<string>();
    }

    private static bool Holds(FieldType type, RuleOperator op, string value, SmartRule rule, DateTimeOffset now)
    {
        if (op == RuleOperator.Contains) return value.Contains(rule.Value, StringComparison.CurrentCultureIgnoreCase);

        if (op is RuleOperator.InLast or RuleOperator.Before or RuleOperator.After)
        {
            if (Date(value) is not { } date) return false;
            if (op == RuleOperator.Before) return date < Date(rule.Value);
            if (op == RuleOperator.After) return date > Date(rule.Value);

            // Whole days: "in the last 1 day" is since yesterday.
            return date >= DateOnly.FromDateTime(now.DateTime).AddDays(-(int)Number(rule.Value)!.Value);
        }

        if (type == FieldType.Number)
        {
            if (Number(value) is not { } number) return false;
            var wanted = Number(rule.Value)!.Value;
            return op switch
            {
                RuleOperator.Less => number < wanted,
                RuleOperator.More => number > wanted,
                RuleOperator.Between => Number(rule.SecondValue) is { } other
                                        && number >= Math.Min(wanted, other) && number <= Math.Max(wanted, other),
                _ => number == wanted,
            };
        }

        return string.Equals(value, rule.Value, StringComparison.CurrentCultureIgnoreCase);
    }

    private static IEnumerable<SmartSong> Order(IEnumerable<SmartSong> songs, SmartRules rules, int seed)
    {
        if (rules.Sort == SmartSort.Random)
            return songs.OrderBy(s => HashCode.Combine(seed, s.Track.RecordingId));

        IComparable? Key(SmartSong s) => rules.Sort switch
        {
            SmartSort.Artist => s.Track.Artist,
            SmartSort.Album => s.Track.Album,
            SmartSort.Year => s.Year,
            SmartSort.Duration => s.Track.Duration,
            SmartSort.Added => s.Track.AddedAt,
            SmartSort.PlayCount => s.PlayCount,
            SmartSort.LastPlayed => s.LastPlayed,
            _ => s.Track.Title,
        };
        var comparer = Comparer<IComparable?>.Create((a, b) => a is string x && b is string y
            ? StringComparer.CurrentCultureIgnoreCase.Compare(x, y)
            : Comparer<IComparable?>.Default.Compare(a, b));

        // Songs without the value come last in both directions.
        var known = songs.OrderBy(s => Key(s) is null);
        var sorted = rules.Descending ? known.ThenByDescending(Key, comparer) : known.ThenBy(Key, comparer);

        // An album keeps its own order; everything else falls back to the title.
        return sorted
            .ThenBy(s => rules.Sort == SmartSort.Album ? s.Track.DiscNumber : null)
            .ThenBy(s => rules.Sort == SmartSort.Album ? s.Track.TrackNumber : null)
            .ThenBy(s => s.Track.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(s => s.Track.RecordingId);
    }

    private static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null,
    };

    private static string? Write(double? number) => number?.ToString(CultureInfo.InvariantCulture);

    private static string? Day(DateTimeOffset? time, DateTimeOffset now) =>
        time?.ToOffset(now.Offset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static double? Number(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;

    // A custom date may be only a year or a month, or a full UTC time; the first two count from their first day.
    private static DateOnly? Date(string? value)
    {
        if (value is null) return null;
        var text = value.Length switch { 4 => value + "-01-01", 7 => value + "-01", _ => value };
        return DateOnly.TryParseExact(text.Length > 10 ? text[..10] : text, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date : null;
    }
}
