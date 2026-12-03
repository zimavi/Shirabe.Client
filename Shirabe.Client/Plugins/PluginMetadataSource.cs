using System.Runtime.CompilerServices;

using Shirabe.Client.Localization;
using Shirabe.Core.Library;
using Shirabe.Metadata;
using Shirabe.PluginHost;
using Shirabe.Plugins;

namespace Shirabe.Client.Plugins;

/// <summary>A document a plugin offers for a song, checked, so it can go to the preview.</summary>
public sealed record FoundMetadata(string PluginName, string Title, string? Description, MetadataDocument Document)
{
    public string By => Loc.Get("Properties_FoundBy", PluginName);
}

/// <summary>
/// Metadata from the plugins' metadata providers. It is a search the person asked for, so every plugin that may be asked
/// is, and all their results are listed, in the user's order. Only valid community documents get through.
/// </summary>
public sealed class PluginMetadataSource(PluginManager plugins)
{
    private const int MaxPerPlugin = 20;
    private const int MaxDocumentLength = 1024 * 1024;
    private const int MaxLineLength = 200;

    public bool IsAvailable => plugins.MetadataProviders.Count > 0;

    /// <summary>The plugins are asked at once; the results arrive plugin by plugin.</summary>
    /// <param name="failed">Told the name of a plugin that gave no answer: it threw or took too long (its log says which).</param>
    public async IAsyncEnumerable<FoundMetadata> FindAsync(TrackSummary track, Action<string>? failed = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var info = PluginTracks.From(track);
        var asked = plugins.MetadataProviders.Select(provider => (Provider: provider,
            // Copied inside the call: going through the plugin's list is running its code.
            Answer: provider.CallAsync<MetadataCandidate[]>(
                async (p, ct) => (await p.FindAsync(info, ct))?.Take(MaxPerPlugin).ToArray() ?? [], cancellationToken))).ToList();

        foreach (var (provider, answer) in asked)
        {
            if (await answer is not { } candidates)
            {
                failed?.Invoke(provider.PluginName);
                continue;
            }

            foreach (var candidate in candidates)
            {
                if (Check(provider.PluginName, candidate, out var problem) is { } found) yield return found;
                else provider.Log($"A result was refused: {problem}");
            }
        }
    }

    // Checked like anything from outside.
    private static FoundMetadata? Check(string pluginName, MetadataCandidate? candidate, out string problem)
    {
        problem = "";
        if (candidate is null || string.IsNullOrWhiteSpace(candidate.Title)) problem = "it has no title.";
        else if (candidate.DocumentJson is not { Length: <= MaxDocumentLength } json)
            problem = "its document is missing or larger than 1 MiB.";
        else if (!MetadataDocument.TryParseFile(json, out var documents, out var error)) problem = $"{error}";
        else if (documents.Count != 1) problem = "it must hold exactly one document.";
        else if (documents[0].Layer != "community") problem = "its layer must be community.";
        else if (documents[0].Validate().FirstOrDefault(p => p.IsError) is { } broken)
            problem = $"{broken.Path}: {broken.Message}";
        else
            return new FoundMetadata(pluginName, Line(candidate.Title),
                string.IsNullOrWhiteSpace(candidate.Description) ? null : Line(candidate.Description), documents[0]);

        return null;
    }

    private static string Line(string text)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length <= MaxLineLength ? text : text[..MaxLineLength] + "…";
    }
}