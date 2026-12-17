using Avalonia.Platform;

namespace Shirabe.Client.Services;

public sealed record ChangelogRelease(string Version, IReadOnlyList<ChangelogLine> Lines);

/// <summary>A section's heading ("Features"), or one change under it.</summary>
public sealed record ChangelogLine(string Text, bool IsHeading)
{
    public bool IsChange => !IsHeading;
}

/// <summary>
/// What changed in each release, built into the app by the release workflow (packaging/whatsnew.sh). A build from
/// source has none.
/// </summary>
public static class Changelog
{
    private static readonly Uri Asset = new("avares://Shirabe.Client/Assets/whatsnew.md");

    public static IReadOnlyList<ChangelogRelease> Embedded()
    {
        if (!AssetLoader.Exists(Asset)) return [];

        using var reader = new StreamReader(AssetLoader.Open(Asset));
        return Parse(reader.ReadToEnd());
    }

    /// <summary>
    /// "# version", "## section", "- change", and lines indented under a change that belong to it. Others are skipped.
    /// </summary>
    public static IReadOnlyList<ChangelogRelease> Parse(string text)
    {
        var releases = new List<ChangelogRelease>();
        List<ChangelogLine>? lines = null;
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.StartsWith("# ", StringComparison.Ordinal))
                releases.Add(new ChangelogRelease(line[2..].Trim(), lines = []));
            else if (lines is null) continue;
            else if (line.StartsWith("## ", StringComparison.Ordinal))
                lines.Add(new ChangelogLine(line[3..].Trim(), true));
            else if (line.StartsWith("- ", StringComparison.Ordinal))
                lines.Add(new ChangelogLine(line[2..].Trim(), false));
            else if (line.StartsWith("  ", StringComparison.Ordinal) && lines is [.., { IsChange: true } change])
                lines[^1] = change with { Text = change.Text + "\n" + line.Trim() };
        }

        return releases;
    }

    /// <summary>
    /// Call once per start: remembers the running version and returns the releases to show for an update to it, none
    /// when this start is not one or the person has switched that off.
    /// </summary>
    /// <param name="usedBefore">
    /// There was a library already. Tells an update from a version that did not remember itself from a first install.
    /// </param>
    public static IReadOnlyList<ChangelogRelease> OnStart(AppSettings settings,
        IReadOnlyList<ChangelogRelease> releases, string current, bool usedBefore)
    {
        var last = settings.LastRunVersion;
        settings.LastRunVersion = current;
        if (!settings.ShowChangelogAfterUpdate) return [];

        if (last is null) return usedBefore ? [.. releases.Where(release => release.Version == current)] : [];
        if (!UpdateNotifier.IsNewer(current, last)) return [];

        return
        [
            .. releases.Where(release => UpdateNotifier.IsNewer(release.Version, last) &&
                                         !UpdateNotifier.IsNewer(release.Version, current)),
        ];
    }
}