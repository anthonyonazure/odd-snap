using OddSnap.Mac.Capture;
using OddSnap.Mac.Platform;
using Xunit;

namespace OddSnap.Mac.Tests;

public sealed class CaptureTests
{
    [Fact]
    public void AreaCapture_UsesInteractiveSelection()
    {
        var args = ScreencaptureEngine.BuildArguments(new CaptureRequest(CaptureKind.Area, "/tmp/a.png", PlaySound: true, IncludeWindowShadow: false), null);
        Assert.Equal(["-i", "-s", "-t", "png", "/tmp/a.png"], args);
    }

    [Fact]
    public void WindowCapture_DropsTheShadowUnlessAsked()
    {
        var noShadow = ScreencaptureEngine.BuildArguments(new CaptureRequest(CaptureKind.Window, "/tmp/w.png", PlaySound: false, IncludeWindowShadow: false), null);
        Assert.Equal(["-i", "-w", "-o", "-x", "-t", "png", "/tmp/w.png"], noShadow);

        var shadow = ScreencaptureEngine.BuildArguments(new CaptureRequest(CaptureKind.Window, "/tmp/w.png", PlaySound: true, IncludeWindowShadow: true), null);
        Assert.DoesNotContain("-o", shadow);
    }

    [Fact]
    public void FullScreen_TargetsTheDisplayUnderThePointer()
    {
        var request = new CaptureRequest(CaptureKind.FullScreen, "/tmp/f.png", PlaySound: false, IncludeWindowShadow: false);
        Assert.Equal(["-D", "2", "-x", "-t", "png", "/tmp/f.png"], ScreencaptureEngine.BuildArguments(request, 2));
        Assert.Equal(["-m", "-x", "-t", "png", "/tmp/f.png"], ScreencaptureEngine.BuildArguments(request, null));
    }

    [Fact]
    public void Interpret_UsesTheFileNotTheExitCode()
    {
        using var home = new TempHome();
        var path = Path.Combine(home.Root, "shot.png");
        var area = new CaptureRequest(CaptureKind.Area, path, true, false);
        var full = new CaptureRequest(CaptureKind.FullScreen, path, true, false);

        // No file: an interactive capture was cancelled; a full screen capture failed.
        Assert.Equal(CaptureOutcome.Cancelled, ScreencaptureEngine.Interpret(area, 1, "", cancelled: false).Outcome);
        var failed = ScreencaptureEngine.Interpret(full, 1, "could not create image", cancelled: false);
        Assert.Equal(CaptureOutcome.Failed, failed.Outcome);
        Assert.Equal("could not create image", failed.Error);

        File.WriteAllBytes(path, TestImages.Png(4, 3));
        var captured = ScreencaptureEngine.Interpret(area, 1, "", cancelled: false);
        Assert.Equal(CaptureOutcome.Captured, captured.Outcome);
        Assert.Equal(path, captured.FilePath);
    }

    [Fact]
    public void DisplayNumber_IsThePositionInTheActiveList()
    {
        Assert.Equal(1, DisplayLocator.DisplayNumberFor(7, [7, 9]));
        Assert.Equal(2, DisplayLocator.DisplayNumberFor(9, [7, 9]));
        Assert.Null(DisplayLocator.DisplayNumberFor(3, [7, 9]));
    }

    [Theory]
    [InlineData(new[] { "--capture", "window" }, LaunchAction.Capture, CaptureKind.Window)]
    [InlineData(new[] { "--capture", "fullscreen" }, LaunchAction.Capture, CaptureKind.FullScreen)]
    [InlineData(new[] { "--capture" }, LaunchAction.Capture, CaptureKind.Area)]
    [InlineData(new[] { "--settings" }, LaunchAction.Settings, CaptureKind.Area)]
    [InlineData(new[] { "-psn_0_12345", "--history" }, LaunchAction.History, CaptureKind.Area)]
    [InlineData(new string[0], LaunchAction.None, CaptureKind.Area)]
    public void LaunchCommand_ParsesSwitches(string[] args, LaunchAction action, CaptureKind kind)
    {
        var command = LaunchCommand.Parse(args);
        Assert.Equal(action, command.Action);
        Assert.Equal(kind, command.CaptureKind);
    }

    [Fact]
    public void LaunchCommand_EditNeedsAFile()
    {
        Assert.Equal(new LaunchCommand(LaunchAction.Edit, Path: "/tmp/x.png"), LaunchCommand.Parse(["--edit", "/tmp/x.png"]));
        Assert.Equal(LaunchAction.None, LaunchCommand.Parse(["--edit"]).Action);
    }
}
