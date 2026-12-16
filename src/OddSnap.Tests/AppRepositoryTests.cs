using OddSnap.Services;
using Xunit;

namespace OddSnap.Tests;

public sealed class AppRepositoryTests
{
    [Fact]
    public void AnUnsetOrMalformedRepositoryMeansTheUpstreamProject()
    {
        Assert.Equal(AppRepository.Upstream, AppRepository.Resolve(null));
        Assert.Equal(AppRepository.Upstream, AppRepository.Resolve(""));
        Assert.Equal(AppRepository.Upstream, AppRepository.Resolve("https://evil.example/x"));
        Assert.Equal(AppRepository.Upstream, AppRepository.Resolve("owner/name/extra"));
    }

    [Fact]
    public void AForksRepositoryIsUsedWhenTheBuildNamesIt()
    {
        Assert.Equal("anthonyonazure/odd-snap", AppRepository.Resolve(" anthonyonazure/odd-snap "));
    }

    [Fact]
    public void AnOrdinaryBuildUpdatesFromTheUpstreamProject()
    {
        // Test builds are made without ODDSNAP_UPDATE_REPOSITORY.
        Assert.Equal(AppRepository.Upstream, AppRepository.Name);
        Assert.Equal("https://api.github.com/repos/jasperdevs/odd-snap/releases/latest", AppRepository.LatestReleaseApi);
    }
}
