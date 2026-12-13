using OddSnap.Mac.Capture;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using Xunit;

namespace OddSnap.Mac.Tests;

/// <summary>
/// A dragged area captures the moment the mouse comes up. "Press Enter to confirm a selection" is
/// the only thing that makes it wait for Return, and it is off unless turned on. The gestures
/// themselves are played on the helper by scripts/mac/test-overlay.sh.
/// </summary>
public sealed class SelectionConfirmTests
{
    // The capture part of a settings file written before the switch existed, as it is on the Macs
    // that reported the problem: a 500 ms pause after release.
    private const string OldSettingsFile = """
        {
          "SaveToFile": true,
          "AfterCapture": "PreviewAndCopy",
          "CaptureDelaySeconds": 0,
          "ReleaseCaptureDelayMs": 500,
          "MenuStyle": "Panel"
        }
        """;

    [Fact]
    public void ConfirmingIsOffByDefault()
    {
        Assert.False(new MacSettings().ConfirmSelectionWithEnter);

        using var home = new TempHome();
        Assert.False(new MacSettingsStore(home.Paths, new InMemorySecretStore()).Load().ConfirmSelectionWithEnter);
    }

    [Fact]
    public void AnOldPauseAfterReleaseNowMeansCaptureAtOnce()
    {
        using var home = new TempHome();
        WriteSettings(home, OldSettingsFile);

        var settings = new MacSettingsStore(home.Paths, new InMemorySecretStore()).Load();

        Assert.False(settings.ConfirmSelectionWithEnter);
        var args = AreaArguments(settings);
        Assert.DoesNotContain("--confirm-with-return", args);
        Assert.DoesNotContain("--release-delay", args);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(300, false)]
    [InlineData(500, false)]
    [InlineData(1000, false)]
    [InlineData(77, false)]
    [InlineData(-1, true)]
    public void OnlyTheOldWaitForReturnChoiceTurnsConfirmingOn(int oldDelayMs, bool confirm)
    {
        using var home = new TempHome();
        WriteSettings(home, OldSettingsFile.Replace("\"ReleaseCaptureDelayMs\": 500", $"\"ReleaseCaptureDelayMs\": {oldDelayMs}", StringComparison.Ordinal));

        var settings = new MacSettingsStore(home.Paths, new InMemorySecretStore()).Load();

        Assert.Equal(confirm, settings.ConfirmSelectionWithEnter);
        Assert.Equal(confirm, AreaArguments(settings).Contains("--confirm-with-return"));
    }

    [Fact]
    public void TheOldDelayIsNeverWrittenBack()
    {
        using var home = new TempHome();
        WriteSettings(home, OldSettingsFile);
        var store = new MacSettingsStore(home.Paths, new InMemorySecretStore());

        var settings = store.Load();
        settings.ConfirmSelectionWithEnter = true;
        store.Save(settings);

        var text = File.ReadAllText(home.Paths.SettingsPath);
        Assert.DoesNotContain("ReleaseCaptureDelayMs", text, StringComparison.Ordinal);
        Assert.Contains("\"ConfirmSelectionWithEnter\": true", text, StringComparison.Ordinal);
        Assert.True(new MacSettingsStore(home.Paths, new InMemorySecretStore()).Load().ConfirmSelectionWithEnter);
    }

    [Fact]
    public void TheSwitchReachesTheSelectionScreen()
    {
        var off = NativeCaptureEngine.BuildArguments(new CaptureRequest(CaptureKind.Area, "/tmp/a.png", true, false));
        Assert.Equal(["overlay", "--mode", "area", "--out", "/tmp/a.png", "--timeout", "300"], off);

        var on = NativeCaptureEngine.BuildArguments(new CaptureRequest(CaptureKind.Area, "/tmp/a.png", true, true, ConfirmWithEnter: true));
        Assert.Equal(["overlay", "--mode", "area", "--out", "/tmp/a.png", "--timeout", "300", "--confirm-with-return", "--shadow"], on);
    }

    private static void WriteSettings(TempHome home, string json)
    {
        Directory.CreateDirectory(home.Paths.DataDirectory);
        File.WriteAllText(home.Paths.SettingsPath, json);
    }

    private static IReadOnlyList<string> AreaArguments(MacSettings settings) =>
        NativeCaptureEngine.BuildArguments(new CaptureRequest(CaptureKind.Area, "/tmp/a.png", true, settings.IncludeWindowShadow, settings.ConfirmSelectionWithEnter));
}
