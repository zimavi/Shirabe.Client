using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Shirabe.Core.Lyrics;

/// <summary>
/// Reads TTML lyrics as Apple Music and Better Lyrics write them: every <c>&lt;p begin end&gt;</c> is a line, the timed
/// <c>&lt;span&gt;</c>s inside it are its words. Background vocals (<c>ttm:role="x-bg"</c>) are added to the line in
/// parentheses. Translations and transliterations are read from the head (<c>iTunesMetadata</c>, one <c>&lt;text for&gt;</c>
/// per <c>itunes:key</c> of a line; the first language of each; one that only repeats the line is dropped); the inline kind (<c>x-translation</c>, <c>x-roman</c>) is
/// left out for now. The file is untrusted: documents with a DOCTYPE (where entity-expansion attacks live) are refused, and
/// nothing is fetched.
/// </summary>
public static partial class TtmlParser
{
    [GeneratedRegex(@"^(?:(\d+):)?(\d+):(\d+(?:\.\d+)?)$")]
    private static partial Regex Clock();

    [GeneratedRegex(@"^(\d+(?:\.\d+)?)(h|m|s|ms)?$")]
    private static partial Regex Offset();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <returns>The lines in time order; null when the text is not well-formed TTML.</returns>
    public static IReadOnlyList<LyricLine>? Parse(string xml)
    {
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml.TrimStart('﻿')),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }

        if (document.Root is not { } root || root.Name.LocalName != "tt") return null;

        var voices = new Voices(root);
        var translations = SubTexts(root, "translation");
        var romanizations = SubTexts(root, "transliteration");
        var lines = new List<LyricLine>();
        foreach (var p in root.Descendants().Where(e => e.Name.LocalName == "p"))
            if (ReadLine(p, voices) is { } line)
                lines.Add(Attribute(p, "key") is { } key
                    ? WithSubTexts(line, translations.GetValueOrDefault(key), romanizations.GetValueOrDefault(key))
                    : line);

        return WithInterludes([.. lines.OrderBy(l => l.Start)]);
    }

    /// <summary>The <c>&lt;text for&gt;</c> elements of the first <paramref name="kind"/> block, by the line key they belong to.</summary>
    private static Dictionary<string, XElement> SubTexts(XElement root, string kind)
    {
        var texts = new Dictionary<string, XElement>();
        var block = root.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == kind && e.Parent?.Name.LocalName == kind + "s");
        foreach (var text in block?.Elements().Where(e => e.Name.LocalName == "text") ?? [])
            if (Attribute(text, "for") is { } key)
                texts.TryAdd(key, text); // a repeated key: the first one counts

        return texts;
    }

    // shortcut: only the lead vocal's translation and romanization are shown (spans with a role, such as x-bg, are
    // skipped); give the background vocal its own when a file that has them turns up.
    private static LyricLine WithSubTexts(LyricLine line, XElement? translation, XElement? romanization)
    {
        // What the sub-texts are compared with: the line without the background vocal that was added to its end.
        var lead = line.Background is null ? line.Text : line.Text[..^line.Background.Length];
        var translated = translation is null ? null : SaysMore(OwnText(translation), lead);
        var romanized = romanization is null ? null : SaysMore(OwnText(romanization), lead);
        var words = romanized is null ? [] : TimedWords(romanization!);
        return line with
        {
            Translation = translated,
            Romanization = romanized,
            RomanizationWords = words.Count > 0 ? words : null,
        };
    }

    /// <returns>The text, or null when it is empty or only repeats the line (case, spacing and punctuation aside).</returns>
    private static string? SaysMore(string text, string line)
    {
        if (text.Length == 0) return null;

        // Marks stay: they are part of the letter (a macron, a vowel sign).
        static string Letters(string s) => string.Concat(s.Normalize().Where(c => !char.IsPunctuation(c) && !char.IsWhiteSpace(c)));

        var letters = Letters(text);
        var repeats = letters.Length > 0
            ? letters.Equals(Letters(line), StringComparison.OrdinalIgnoreCase)
            : text == line.Trim(); // nothing but punctuation: only the very same counts
        return repeats ? null : text;
    }

    /// <summary>The element's text without the spans that have a role (a background vocal, an inline translation).</summary>
    private static string OwnText(XElement element) => Clean(string.Concat(element.Nodes().Select(node => node switch
    {
        XText t => t.Value,
        XElement span when Attribute(span, "role") is null => span.Value,
        _ => "",
    })));

    /// <summary>A break between lines this long (or before the first line) is a line of its own with no text: the view shows a pause there.</summary>
    private static readonly TimeSpan InterludeLength = TimeSpan.FromSeconds(5);

    private static List<LyricLine> WithInterludes(List<LyricLine> lines)
    {
        var result = new List<LyricLine>();
        TimeSpan? sungUntil = TimeSpan.Zero; // the latest end so far (lines can overlap a little)
        foreach (var line in lines)
        {
            if (sungUntil is { } from && line.Start - from >= InterludeLength)
                result.Add(new LyricLine(from, line.Start, ""));
            result.Add(line);
            // A line with no end leaves the answer open: no pause is guessed after it.
            sungUntil = line.End is { } end ? (sungUntil is { } before && before > end ? before : end) : null;
        }

        return result;
    }

    /// <summary>Which singer a line belongs to: the first person, any other person, or a group (harmony), by <c>ttm:agent</c>.</summary>
    private sealed class Voices
    {
        private readonly Dictionary<string, bool> _isGroup = [];
        private string? _first;

        public Voices(XElement root)
        {
            foreach (var agent in root.Descendants()
                         .Where(e => e.Name.LocalName == "agent" && e.Parent?.Name.LocalName == "metadata"))
                if (Attribute(agent, "id") is { } id)
                {
                    var group = Attribute(agent, "type") == "group";
                    _isGroup[id] = group;
                    if (!group) _first ??= id;
                }
        }

        public LyricVoice Of(XElement line)
        {
            if (Attribute(line, "agent") is not { } id) return LyricVoice.First;
            if (_isGroup.GetValueOrDefault(id)) return LyricVoice.Group;

            _first ??= id; // a file without a head: the first singer met is the first one
            return id == _first ? LyricVoice.First : LyricVoice.Second;
        }
    }

    private static LyricLine? ReadLine(XElement p, Voices voices)
    {
        var text = new StringBuilder();
        var background = new List<string>();
        var backgroundWords = new List<LyricWord>();
        var words = new List<LyricWord>();

        foreach (var node in p.Nodes())
        {
            switch (node)
            {
                case XText t:
                    text.Append(t.Value);
                    if (words.Count > 0 && t.Value.Length > 0 && char.IsWhiteSpace(t.Value[0]))
                        MarkSpaceAfterLastWord(words);
                    break;
                case XElement { Name.LocalName: "br" }:
                    text.Append(' ');
                    break;
                case XElement span when span.Name.LocalName == "span":
                    switch (Attribute(span, "role"))
                    {
                        case "x-translation" or "x-roman":
                            break;
                        case "x-bg":
                            if (OwnText(span) is { Length: > 0 } sung) background.Add(sung);
                            backgroundWords.AddRange(BackgroundWords(span));
                            break;
                        default:
                            // shortcut: spacing comes from the file's own whitespace between spans (Apple's rule); a file with
                            // no whitespace at all between word spans reads as one long word, check against a real file
                            text.Append(span.Value);
                            if (Time(span, "begin") is { } from && Time(span, "end") is { } to)
                                words.Add(new LyricWord(from, to, span.Value.Trim(),
                                    span.Value.Length > 0 && char.IsWhiteSpace(span.Value[^1])));
                            break;
                    }

                    break;
            }
        }

        // A line without its own start takes its first timed word's; one with neither cannot be placed in time.
        var start = Time(p, "begin") ?? words.Cast<LyricWord?>().FirstOrDefault()?.Start;
        if (start is null) return null;

        var end = Time(p, "end") ?? words.Cast<LyricWord?>().LastOrDefault()?.End;
        var line = Clean(text.ToString());

        // Apple writes the parentheses into the background text itself; add them only where the file did not.
        var sungBackground = background.Count == 0
            ? null
            : string.Join(" ", background.Select(sung => sung.StartsWith('(') ? sung : $"({sung})"));
        if (sungBackground is not null) line = Clean($"{line} {sungBackground}");

        return new LyricLine(start, end, line, words.Count > 0 ? words : null, sungBackground,
            backgroundWords.Count > 0 ? backgroundWords : null, voices.Of(p));
    }

    // The timed spans inside a background vocal; the parentheses are put on the first and last word when the file left them off.
    private static List<LyricWord> BackgroundWords(XElement background)
    {
        var words = TimedWords(background);
        if (words.Count > 0 && !words[0].Text.StartsWith('(')) words[0] = words[0] with { Text = "(" + words[0].Text };
        if (words.Count > 0 && !words[^1].Text.EndsWith(')'))
            words[^1] = words[^1] with { Text = words[^1].Text + ")" };
        return words;
    }

    private static List<LyricWord> TimedWords(XElement parent)
    {
        var words = new List<LyricWord>();
        foreach (var node in parent.Nodes())
        {
            if (node is XText t && words.Count > 0 && t.Value.Length > 0 && char.IsWhiteSpace(t.Value[0]))
                MarkSpaceAfterLastWord(words);
            else if (node is XElement { Name.LocalName: "span" } span && Attribute(span, "role") is null &&
                     Time(span, "begin") is { } from && Time(span, "end") is { } to)
                words.Add(new LyricWord(from, to, span.Value.Trim(),
                    span.Value.Length > 0 && char.IsWhiteSpace(span.Value[^1])));
        }

        return words;
    }

    private static void MarkSpaceAfterLastWord(List<LyricWord> words) =>
        words[^1] = words[^1] with { SpaceAfter = true };

    private static string Clean(string text) => Spaces().Replace(text, " ").Trim();

    private static string? Attribute(XElement element, string localName) =>
        element.Attributes().FirstOrDefault(a => a.Name.LocalName == localName)?.Value;

    private static TimeSpan? Time(XElement element, string name) =>
        Attribute(element, name) is { } value && TryParseTime(value.Trim(), out var time) ? time : null;

    /// <summary>Clock time (<c>1:02:03.5</c>, <c>02:03.5</c>) or offset time (<c>12.5s</c>, <c>1500ms</c>, <c>2m</c>, <c>1h</c>). Frames and ticks are not guessed at.</summary>
    public static bool TryParseTime(string value, out TimeSpan time)
    {
        time = default;
        if (Clock().Match(value) is { Success: true } clock)
        {
            var hours = clock.Groups[1].Success ? int.Parse(clock.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
            var minutes = int.Parse(clock.Groups[2].Value, CultureInfo.InvariantCulture);
            time = TimeSpan.FromHours(hours) + TimeSpan.FromMinutes(minutes)
                                             + TimeSpan.FromSeconds(double.Parse(clock.Groups[3].Value,
                                                 CultureInfo.InvariantCulture));
            return true;
        }

        if (Offset().Match(value) is not { Success: true } offset) return false;

        var amount = double.Parse(offset.Groups[1].Value, CultureInfo.InvariantCulture);
        time = offset.Groups[2].Value switch
        {
            "h" => TimeSpan.FromHours(amount),
            "m" => TimeSpan.FromMinutes(amount),
            "ms" => TimeSpan.FromMilliseconds(amount),
            _ => TimeSpan.FromSeconds(amount), // "s", and a bare number (lenient: strictly it needs a unit)
        };
        return true;
    }
}