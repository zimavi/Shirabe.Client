using Shirabe.Client.Services;

namespace Shirabe.Client.ViewModels;

/// <summary>The "What's new" dialog.</summary>
/// <param name="releases">Newest first, at least one.</param>
public sealed class ChangelogViewModel(IReadOnlyList<ChangelogRelease> releases) : DialogViewModel
{
    public IReadOnlyList<ChangelogRelease> Releases { get; } = releases;

    public string ReleasePage => GitHubReleases.ReleasePage(Releases[0].Version);
}