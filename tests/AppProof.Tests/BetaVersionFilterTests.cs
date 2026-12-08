using AppProof.Services;
using Xunit;

namespace AppProof.Tests;

public class BetaVersionFilterTests
{
    [Theory]
    [InlineData("Git.Git", "2.56.1.2")]
    [InlineData("OpenJS.NodeJS.24", "24.22.3")]
    [InlineData("Sidekick-Poe.Sidekick", "v2026.10.1")]
    [InlineData("DevToys.DevToys", "2.0.8.0")]
    public void StablePackages_AreNotFilteredOut(string id, string version)
    {
        Assert.False(BetaVersionFilter.IsPreRelease(id, version));
    }

    [Theory]
    [InlineData("Vendor.App", "2.0.0-alpha.1")]
    [InlineData("Vendor.App", "2.0.0-beta")]
    [InlineData("Vendor.App", "3.1.0-rc1")]
    [InlineData("Vendor.App", "4.0-preview")]
    [InlineData("Vendor.App", "4.0-prerelease")]
    [InlineData("Vendor.App", "1.0-canary")]
    [InlineData("Vendor.App", "2026.12-nightly")]
    [InlineData("Vendor.App", "1.5-dev")]
    [InlineData("Mozilla.Firefox", "135b4")]
    [InlineData("Microsoft.VisualStudioCode.Insiders", "1.96.0")]
    [InlineData("Mozilla.Firefox.Beta", "135.0")]
    [InlineData("Google.Chrome.Canary", "134.0.0")]
    [InlineData("Some.App.Nightly.X64", "2.0.0")]
    public void PreReleasePackages_AreFilteredOut(string id, string version)
    {
        Assert.True(BetaVersionFilter.IsPreRelease(id, version));
    }
}
