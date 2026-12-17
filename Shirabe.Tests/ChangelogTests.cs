using Shirabe.Client.Services;

using Xunit;

namespace Shirabe.Tests;

public class ChangelogTests
{
    private const string Text = """
        # 1.2.0

        ## Breaking changes

        - move the data
          the folder is new.

        ## Features

        - ui: add a page

        # 1.1.0

        ## Bug fixes

        - repair seeking

        # 1.0.0

        ## Features

        - first
        """;

    private static readonly IReadOnlyList<ChangelogRelease> Releases = Changelog.Parse(Text);

    [Fact]
    public void It_reads_releases_their_sections_and_changes()
    {
        Assert.Equal(["1.2.0", "1.1.0", "1.0.0"], Releases.Select(release => release.Version));
        Assert.Equal(
            [
                new ChangelogLine("Breaking changes", true),
                new ChangelogLine("move the data\nthe folder is new.", false),
                new ChangelogLine("Features", true),
                new ChangelogLine("ui: add a page", false),
            ],
            Releases[0].Lines);
        Assert.Empty(Changelog.Parse(""));
    }

    [Theory]
    [InlineData("1.0.0", "1.2.0", true, "1.2.0 1.1.0")] // an update shows every release that was skipped
    [InlineData("1.0.0", "1.1.0", true, "1.1.0")] // and none that is newer than the running one
    [InlineData("1.2.0-beta.1", "1.2.0", true, "1.2.0")]
    [InlineData(null, "1.2.0", true, "1.2.0")] // used before the version was remembered
    [InlineData(null, "1.2.0", false, "")] // a first install
    [InlineData("1.2.0", "1.2.0", true, "")]
    [InlineData("1.2.0", "1.1.0", true, "")] // a downgrade
    public void The_first_start_of_a_newer_version_shows_what_changed(string? last, string current, bool usedBefore,
        string shown)
    {
        var settings = new AppSettings { LastRunVersion = last };

        var releases = Changelog.OnStart(settings, Releases, current, usedBefore);

        Assert.Equal(shown, string.Join(' ', releases.Select(release => release.Version)));
        Assert.Equal(current, settings.LastRunVersion);
    }

    [Fact]
    public void Switched_off_it_shows_nothing_and_still_remembers_the_version()
    {
        var settings = new AppSettings { LastRunVersion = "1.0.0", ShowChangelogAfterUpdate = false };

        Assert.Empty(Changelog.OnStart(settings, Releases, "1.2.0", usedBefore: true));
        Assert.Equal("1.2.0", settings.LastRunVersion);
    }
}