using OddSnap.Services;
using Xunit;

namespace OddSnap.Tests;

public sealed class AppRepositoryTests
{
    [Fact]
    public void ForkAndUpstreamNeverShareAnUpdateCache()
    {
        Assert.Equal("update-check.json", AppRepository.UpdateCacheFileName(AppRepository.Upstream));
        Assert.Equal("update-check-anthonyonazure-odd-snap.json", AppRepository.UpdateCacheFileName("anthonyonazure/odd-snap"));
    }

    [Theory]
    [InlineData("OddSnap-Anthony-Setup-x64.exe", "x64", true)]
    [InlineData("OddSnap-Setup-win-x64.exe", "x64", true)]
    [InlineData("OddSnap-Anthony-Setup-arm64.exe", "x64", false)]
    [InlineData("OddSnap-Anthony-Setup-x86.exe", "x64", false)]
    [InlineData("OddSnap-Anthony-Portable-arm64.zip", "arm64", true)]
    public void UpdateDownloadsMatchTheMachineArchitecture(string fileName, string architecture, bool expected)
    {
        Assert.Equal(expected, UpdateService.MatchesArchitecture(fileName, architecture));
    }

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
