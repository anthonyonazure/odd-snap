using Avalonia;
using OddSnap.Mac.Capture;
using OddSnap.Mac.Hotkeys;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using OddSnap.Mac.UI;
using Xunit;

namespace OddSnap.Mac.Tests;

/// <summary>The card after a capture: its actions, where it sits, and the capture menu shortcut.</summary>
public sealed class AfterCaptureTests
{
    [Fact]
    public void EveryCardActionIsUniqueAndHasASymbol()
    {
        var ids = AfterCaptureActions.All.Select(a => a.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        foreach (var action in AfterCaptureActions.All)
        {
            Assert.Contains(action.Id, AppController.CardSymbolIds);
            Assert.False(string.IsNullOrWhiteSpace(action.Description));
        }

        // What leading capture tools offer after a capture is all here.
        foreach (var id in new[] { "copy", "save", "edit", "recognize-text", "translate", "pin", "share", "open-with", "capture-again", "discard", "visual-search" })
            Assert.Contains(id, ids);
    }

    [Fact]
    public void HiddenActionsLeaveTheCardAndUnknownOnesAreDropped()
    {
        var visible = AfterCaptureActions.Visible(["pin", "share"]);
        Assert.DoesNotContain(visible, a => a.Id is "pin" or "share");
        Assert.Equal(AfterCaptureActions.All.Count - 2, visible.Count);

        using var home = new TempHome();
        var settings = new MacSettings { HiddenCardActions = ["pin", "no-such-action", "pin"] };
        settings.Normalize(home.Paths);
        Assert.Equal(["pin"], settings.HiddenCardActions);
        Assert.Equal(CardPlacement.UnderCapture, new MacSettings().CardPlacement);
    }

    [Fact]
    public void AskAiLeavesTheCardWhenItWouldRepeatVisualSearch()
    {
        // Google Lens is the default AI choice, and Visual Search already sends the picture there.
        Assert.DoesNotContain(AfterCaptureActions.Visible([], OddSnap.Services.AiChatProvider.GoogleLens), a => a.Id == "ask-ai");
        Assert.DoesNotContain(AfterCaptureActions.Visible([], OddSnap.Services.AiChatProvider.None), a => a.Id == "ask-ai");
        Assert.Contains(AfterCaptureActions.Visible([], OddSnap.Services.AiChatProvider.Claude), a => a.Id == "ask-ai");
        Assert.Contains(AfterCaptureActions.Visible([], OddSnap.Services.AiChatProvider.GoogleLens), a => a.Id == "visual-search");
    }

    [Fact]
    public void TheHelperReportsWhereACaptureWas()
    {
        using var home = new TempHome();
        var path = Path.Combine(home.Root, "shot.png");
        File.WriteAllBytes(path, TestImages.Png(3, 3));

        var ok = NativeCaptureEngine.Interpret(NativeResult.Parse($$"""{"status":"ok","path":"{{path}}","x":298,"y":138.5,"width":1324,"height":850}""")!, path);
        Assert.Equal(new CaptureArea(298, 138.5, 1324, 850), ok.Area);
        Assert.Equal("rect:298,138.5,1324,850", ok.Area!.Value.RectScript);
        Assert.Equal("window:960,563.5", ok.Area!.Value.WindowScript);

        // A full-screen capture reports a display, not a place.
        var screen = NativeCaptureEngine.Interpret(NativeResult.Parse($$"""{"status":"ok","path":"{{path}}","display":1}""")!, path);
        Assert.Null(screen.Area);
    }

    private static readonly ScreenPlacement.ScreenInfo Air =
        new(new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 30, 1920, 965), 1);

    [Fact]
    public void TheCardSitsUnderTheCaptureCentredAndOnScreen()
    {
        var under = ScreenPlacement.UnderArea(new CaptureArea(400, 200, 600, 300), [Air], 320, 400);
        Assert.Equal(new PixelPoint(540, 510), under);

        // Near the left edge it is kept on screen.
        Assert.Equal(new PixelPoint(8, 510), ScreenPlacement.UnderArea(new CaptureArea(0, 200, 100, 300), [Air], 320, 400));
    }

    [Fact]
    public void TheCardGoesAboveThenBesideThenToTheCorner()
    {
        Assert.Equal(new PixelPoint(540, 390), ScreenPlacement.UnderArea(new CaptureArea(400, 800, 600, 150), [Air], 320, 400));

        // A tall card fits neither under nor above this capture (as on the test Mac), so it goes to its right...
        Assert.Equal(new PixelPoint(1270, 160), ScreenPlacement.UnderArea(new CaptureArea(340, 160, 920, 330), [Air], 320, 500));
        // ...or its left when the capture reaches the right edge.
        Assert.Equal(new PixelPoint(590, 160), ScreenPlacement.UnderArea(new CaptureArea(920, 160, 990, 330), [Air], 320, 500));
        // Nowhere beside a capture as big as the screen: the corner.
        Assert.Null(ScreenPlacement.UnderArea(new CaptureArea(0, 40, 1920, 950), [Air], 320, 400));
    }

    [Fact]
    public void PlacementUsesTheScreenTheCaptureIsOnAndItsScaling()
    {
        var retina = new ScreenPlacement.ScreenInfo(new PixelRect(3840, 0, 3024, 1964), new PixelRect(3840, 50, 3024, 1914), 2);
        // The capture is on the second screen (points 1920 to 3432 across at scaling 2).
        var under = ScreenPlacement.UnderArea(new CaptureArea(2100, 100, 400, 200), [Air, retina], 320, 300);
        Assert.Equal(new PixelPoint(4280, 620), under);
    }

    [Fact]
    public void APinIsTheCapturesRealSizeAndFitsTheScreen()
    {
        var output = new CaptureOutput("/x/shot.png", [], 2648, 1700, DateTime.Now, true, true, null) { Area = new CaptureArea(0, 0, 1324, 850) };
        Assert.Equal((1324.0, 850.0), PinWindow.PointSize(output, null, 1));

        var tall = output with { Height = 13784, Area = new CaptureArea(0, 0, 1324, 850) };
        var (width, height) = PinWindow.PointSize(tall, new PixelRect(0, 0, 1920, 1080), 1);
        Assert.True(height <= 1080 * 0.8 + 0.5);
        Assert.Equal(1324.0 / 6892 * height, width, 1);
    }

    [Fact]
    public void TheCaptureMenuHasAFreeDefaultShortcut()
    {
        var menu = HotkeyCatalog.CaptureMenu.DefaultCombo!;
        Assert.Equal(new HotkeyCombo(MacKeyCodes.Digit2, HotkeyModifiers.Control | HotkeyModifiers.Option), menu);
        Assert.Contains(HotkeyCatalog.CaptureMenu, HotkeyCatalog.All);

        // No default takes an everyday Command shortcut: Save, Close, Reload, Quit, Copy, Paste.
        var everyday = new[] { 0x01, 0x0D, 0x0F, 0x0C, 0x08, 0x09 }.Select(k => new HotkeyCombo(k, HotkeyModifiers.Command));
        foreach (var combo in HotkeyCatalog.All.Select(a => a.DefaultCombo).OfType<HotkeyCombo>())
            Assert.DoesNotContain(combo, everyday);
    }
}
