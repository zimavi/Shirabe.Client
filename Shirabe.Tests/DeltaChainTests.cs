using Shirabe.Client.Services;

using Xunit;

namespace Shirabe.Tests;

public class DeltaChainTests
{
    private static (string, string?) Delta(string version, string from) => (version, $"delta-base:{from}");

    [Fact]
    public void One_delta_built_from_the_local_version_is_used() =>
        Assert.True(DeltaChain.IsUnbroken("0.2.0", "0.2.1", [Delta("0.2.1", "0.2.0")]));

    [Fact]
    public void Deltas_that_follow_each_other_are_used_in_any_feed_order() =>
        Assert.True(DeltaChain.IsUnbroken("0.2.0", "0.3.0-beta.1",
            [Delta("0.3.0-beta.1", "0.2.1"), Delta("0.2.1", "0.2.0")]));

    [Fact]
    public void A_release_without_a_delta_or_missing_from_the_feed_breaks_the_chain() =>
        Assert.False(DeltaChain.IsUnbroken("0.2.0", "0.2.2", [Delta("0.2.2", "0.2.1")]));

    [Fact]
    public void A_delta_built_from_an_older_version_than_the_local_one_is_refused() =>
        Assert.False(DeltaChain.IsUnbroken("0.2.1-beta.1", "0.2.1", [Delta("0.2.1", "0.2.0")]));

    [Fact]
    public void A_stable_release_built_past_a_beta_breaks_the_chain() =>
        Assert.False(DeltaChain.IsUnbroken("0.2.0", "0.2.1",
            [Delta("0.2.1-beta.1", "0.2.0"), Delta("0.2.1", "0.2.0")]));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Fixed a bug.")]
    public void A_delta_that_does_not_name_its_base_is_refused(string? notes) =>
        Assert.False(DeltaChain.IsUnbroken("0.2.0", "0.2.1", [("0.2.1", notes)]));
}
