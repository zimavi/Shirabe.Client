namespace Shirabe.Client.Services;

/// <summary>
/// Whether delta packages may be applied. The updater applies every delta newer than the local package without checking
/// what each was built from, and one applied to the wrong version can "succeed" and leave old files behind. So each
/// delta in the release feed names its base (release.yml writes it), and together they must lead from the local package
/// to the new version. Anything else, such as a release without a delta, one that has dropped out of the feed, or a
/// stable release built past a beta, needs the full package.
/// </summary>
public static class DeltaChain
{
    private const string BasePrefix = "delta-base:";

    /// <param name="localVersion">The version of the package the first delta would be applied to.</param>
    /// <param name="targetVersion">The version being updated to.</param>
    /// <param name="deltas">Every delta that would be applied, with its release notes from the feed.</param>
    public static bool IsUnbroken(string localVersion, string targetVersion,
        IReadOnlyCollection<(string Version, string? Notes)> deltas)
    {
        var bases = new Dictionary<string, string>();
        foreach (var (version, notes) in deltas)
        {
            if (notes?.StartsWith(BasePrefix, StringComparison.Ordinal) != true ||
                !bases.TryAdd(version, notes[BasePrefix.Length..].Trim())) return false;
        }

        // Back from the target, one delta at a time: all of them must be used, and the last must start at the local one.
        var reached = targetVersion;
        for (var step = 0; step < bases.Count; step++)
        {
            if (!bases.TryGetValue(reached, out var previous)) return false;
            reached = previous;
        }

        return reached == localVersion;
    }
}
