using System.Text.RegularExpressions;

using Shirabe.Library.Model;
using Shirabe.Metadata;

namespace Shirabe.Library;

/// <summary>Takes apart the artists of a file's tags, only where that cannot cut a name in half: never at "&amp;", "," or "/".</summary>
internal static partial class ArtistNames
{
    // shortcut: "feat" and "ft" need their dot and "featuring" stays part of the name, add them if libraries need it
    [GeneratedRegex(@"\s+(?<open>[(\[])?\s*(?:feat|ft)\.\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Featuring();

    /// <param name="tag">An artist tag as read, its values separated by <see cref="TagReader.ValueSeparator"/>.</param>
    /// <param name="list">The ARTISTS tag, which names each artist on its own; it is used when it holds several.</param>
    /// <param name="role">The role of everyone who is not featured.</param>
    /// <returns>Each artist once, in the order written.</returns>
    public static IReadOnlyList<CreditedArtist> From(string? tag, string? list, string role)
    {
        var parsed = Values(tag).SelectMany(value => Split(value, role)).ToList();

        var named = Values(list);
        if (named.Length > 1)
        {
            // The list says who, the artist tag says who of them is featured.
            bool In(string name, bool featured) => parsed.Any(p =>
                (p.Role == CreditRoles.Featured) == featured &&
                p.Name.Contains(name, StringComparison.OrdinalIgnoreCase));

            parsed =
            [
                .. named.Select(name => new CreditedArtist(name,
                    In(name, featured: true) && !In(name, featured: false) ? CreditRoles.Featured : role))
            ];
        }

        return [.. parsed.DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static string[] Values(string? tag) => tag?.Split(TagReader.ValueSeparator,
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    private static IEnumerable<CreditedArtist> Split(string value, string role)
    {
        var match = Featuring().Match(value);
        if (match.Success)
        {
            var main = value[..match.Index].Trim();
            var rest = value[(match.Index + match.Length)..].Trim();
            var open = match.Groups["open"].Value;
            if (open.Length > 0)
                // "A (feat. B)" only: with something after the bracket it is not clear what belongs to whom.
                rest = rest.EndsWith(open == "(" ? ')' : ']') ? rest[..^1].Trim() : "";

            if (main.Length > 0 && rest.Length > 0)
                return Split(rest, CreditRoles.Featured).Prepend(new CreditedArtist(main, role));
        }

        return [new CreditedArtist(value, role)];
    }
}