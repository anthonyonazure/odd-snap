using System.Text.Json;
using OddSnap.Mac.Hotkeys;
using OddSnap.Mac.Services;
using Xunit;

namespace OddSnap.Mac.Tests;

public sealed class HotkeyTests
{
    private const HotkeyModifiers ControlShift = HotkeyModifiers.Control | HotkeyModifiers.Shift;

    [Fact]
    public void CarbonModifiers_UseCarbonBits()
    {
        var all = new HotkeyCombo(MacKeyCodes.Digit4, HotkeyModifiers.Control | HotkeyModifiers.Option | HotkeyModifiers.Shift | HotkeyModifiers.Command);
        Assert.Equal(0x1000u | 0x0800u | 0x0200u | 0x0100u, all.CarbonModifiers);
        Assert.Equal(0x1000u | 0x0200u, new HotkeyCombo(0x12, ControlShift).CarbonModifiers);
    }

    [Fact]
    public void Display_FollowsApplesModifierOrder()
    {
        var combo = new HotkeyCombo(MacKeyCodes.Digit4, HotkeyModifiers.Command | HotkeyModifiers.Shift | HotkeyModifiers.Option | HotkeyModifiers.Control);
        Assert.Equal("⌃⌥⇧⌘4", combo.Display);
        Assert.Equal("⌃⌥3", HotkeyCatalog.CaptureFullScreen.DefaultCombo!.Display);
    }

    [Theory]
    [InlineData(MacKeyCodes.Digit3, true)]
    [InlineData(MacKeyCodes.Digit4, true)]
    [InlineData(MacKeyCodes.Digit5, true)]
    [InlineData(0x12, false)]
    public void IsSystemScreenshot_MatchesCommandShiftThreeFourFive(int keyCode, bool expected)
    {
        Assert.Equal(expected, new HotkeyCombo(keyCode, HotkeyModifiers.Command | HotkeyModifiers.Shift).IsSystemScreenshot);
        // The Control variants copy to the clipboard; they are the Mac's too.
        Assert.Equal(expected, new HotkeyCombo(keyCode, HotkeyModifiers.Command | HotkeyModifiers.Shift | HotkeyModifiers.Control).IsSystemScreenshot);
        Assert.False(new HotkeyCombo(keyCode, HotkeyModifiers.Control | HotkeyModifiers.Option).IsSystemScreenshot);
    }

    [Fact]
    public void Defaults_StayClearOfTheMacAndOtherScreenshotTools()
    {
        // Shortcuts another screenshot tool on the same Mac may hold: Control Shift 1 to 4 and
        // Control Command S.
        var taken = new[]
        {
            new HotkeyCombo(0x12, ControlShift),
            new HotkeyCombo(0x13, ControlShift),
            new HotkeyCombo(0x14, ControlShift),
            new HotkeyCombo(0x15, ControlShift),
            new HotkeyCombo(0x01, HotkeyModifiers.Control | HotkeyModifiers.Command),
        };

        var defaults = HotkeyCatalog.All.Where(a => a.DefaultCombo is not null).Select(a => a.DefaultCombo!).ToList();
        Assert.Equal(4, defaults.Count);
        Assert.Equal(defaults.Count, defaults.Distinct().Count());
        foreach (var combo in defaults)
        {
            Assert.False(combo.IsSystemScreenshot);
            Assert.True(combo.HasRequiredModifier);
            Assert.DoesNotContain(combo, taken);
        }
    }

    [Fact]
    public void Refusal_ExplainsWhyAShortcutCannotBeUsed()
    {
        HotkeyCombo? Current(HotkeyAction a) => a.DefaultCombo;
        var area = HotkeyCatalog.CaptureArea;

        Assert.Null(HotkeyCatalog.Refusal(new HotkeyCombo(0x00, HotkeyModifiers.Control | HotkeyModifiers.Command), area, Current));
        Assert.Contains("Control or Command", HotkeyCatalog.Refusal(new HotkeyCombo(0x00, HotkeyModifiers.Option), area, Current));
        Assert.Contains("Mac's own screenshots", HotkeyCatalog.Refusal(new HotkeyCombo(MacKeyCodes.Digit4, HotkeyModifiers.Command | HotkeyModifiers.Shift), area, Current));
        Assert.Contains("Capture Window", HotkeyCatalog.Refusal(HotkeyCatalog.CaptureWindow.DefaultCombo!, area, Current));
        Assert.Contains("can't use that key", HotkeyCatalog.Refusal(new HotkeyCombo(0x24, HotkeyModifiers.Control), area, Current));
        // A function key alone is fine: it types nothing.
        Assert.Null(HotkeyCatalog.Refusal(new HotkeyCombo(0x60, HotkeyModifiers.None), area, Current));
    }

    [Fact]
    public void PressFilter_RunsOnThePressUnlessBusyOrDoubled()
    {
        var filter = new HotkeyPressFilter();
        var t = TimeSpan.FromSeconds(100);

        Assert.True(filter.ShouldRun("capture-area", busy: false, t));
        // The same press arriving twice in a moment is one press.
        Assert.False(filter.ShouldRun("capture-area", busy: false, t + TimeSpan.FromMilliseconds(100)));
        // Another shortcut is independent.
        Assert.True(filter.ShouldRun("capture-window", busy: false, t + TimeSpan.FromMilliseconds(100)));
        // A later press runs again, even though no release was ever seen.
        Assert.True(filter.ShouldRun("capture-area", busy: false, t + TimeSpan.FromSeconds(2)));
        // Nothing starts while a capture is running.
        Assert.False(filter.ShouldRun("capture-full-screen", busy: true, t + TimeSpan.FromSeconds(3)));
        Assert.True(filter.ShouldRun("capture-full-screen", busy: false, t + TimeSpan.FromSeconds(4)));
    }

    [Fact]
    public void KeyCodes_RoundTripThroughPhysicalKeys()
    {
        foreach (var code in new[] { 0x00, MacKeyCodes.Digit4, 0x7A, 0x31 })
        {
            var physical = MacKeyCodes.ToPhysicalKey(code);
            Assert.NotNull(physical);
            Assert.Equal(code, MacKeyCodes.FromPhysicalKey(physical!.Value));
        }

        Assert.True(MacKeyCodes.IsFunctionKey(0x7A));
        Assert.False(MacKeyCodes.IsFunctionKey(0x03));
    }

    [Fact]
    public void Settings_KeepAClearedShortcutApartFromTheDefault()
    {
        var settings = new MacSettings();
        Assert.Equal(HotkeyCatalog.CaptureArea.DefaultCombo, settings.GetHotkey(HotkeyCatalog.CaptureArea));

        settings.SetHotkey(HotkeyCatalog.CaptureArea, null);
        var custom = new HotkeyCombo(0x00, HotkeyModifiers.Control | HotkeyModifiers.Command);
        settings.SetHotkey(HotkeyCatalog.CaptureWindow, custom);

        var json = JsonSerializer.Serialize(settings, MacSettingsStore.JsonOptions);
        Assert.DoesNotContain("Display", json);
        var copy = JsonSerializer.Deserialize<MacSettings>(json, MacSettingsStore.JsonOptions)!;
        Assert.Null(copy.GetHotkey(HotkeyCatalog.CaptureArea));
        Assert.Equal(custom, copy.GetHotkey(HotkeyCatalog.CaptureWindow));
        Assert.Equal(HotkeyCatalog.CaptureFullScreen.DefaultCombo, copy.GetHotkey(HotkeyCatalog.CaptureFullScreen));
    }
}
