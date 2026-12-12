namespace OddSnap.Mac.Hotkeys;

/// <summary>One action a global shortcut can start.</summary>
public sealed record HotkeyAction(string Id, string Title, HotkeyCombo? DefaultCombo);

/// <summary>
/// The actions that take global shortcuts, declared once: the menu bar menu, the settings
/// window and the hotkey registration all read this list.
/// </summary>
public static class HotkeyCatalog
{
    // Defaults use Control Option plus the digit macOS uses for the same capture with Command
    // Shift, so they are easy to remember. They stay clear of the Mac's own screenshot keys
    // (Command Shift 3, 4, 5) and of Control Shift 1 to 4 and Control Command S, which other
    // screenshot tools use, and they all hold Control so they never swallow a typed character.
    public static readonly HotkeyAction CaptureArea = new(
        "capture-area", "Area capture", new HotkeyCombo(MacKeyCodes.Digit4, HotkeyModifiers.Control | HotkeyModifiers.Option));

    public static readonly HotkeyAction CaptureWindow = new(
        "capture-window", "Capture Window", new HotkeyCombo(MacKeyCodes.Digit5, HotkeyModifiers.Control | HotkeyModifiers.Option));

    public static readonly HotkeyAction CaptureFullScreen = new(
        "capture-full-screen", "Fullscreen capture", new HotkeyCombo(MacKeyCodes.Digit3, HotkeyModifiers.Control | HotkeyModifiers.Option));

    // One shortcut that opens the menu bar look at the pointer, to choose any kind of capture or tool.
    public static readonly HotkeyAction CaptureMenu = new(
        "capture-menu", "Capture menu", new HotkeyCombo(MacKeyCodes.Digit2, HotkeyModifiers.Control | HotkeyModifiers.Option));

    // The tools below start without a shortcut, as most of them do on Windows; pick one in Settings.
    public static readonly HotkeyAction ScrollingCapture = new("capture-scrolling", "Scroll capture", null);
    public static readonly HotkeyAction RecordScreen = new("record-screen", "Record", null);
    public static readonly HotkeyAction RecognizeText = new("recognize-text", "OCR", null);
    public static readonly HotkeyAction ScanCode = new("scan-code", "Scan QR or barcode", null);
    public static readonly HotkeyAction PickColor = new("pick-color", "Color picker", null);
    public static readonly HotkeyAction Ruler = new("ruler", "Ruler", null);
    public static readonly HotkeyAction Sticker = new("sticker", "Sticker", null);
    public static readonly HotkeyAction Upscale = new("upscale", "Upscale", null);

    public static IReadOnlyList<HotkeyAction> All { get; } =
    [
        CaptureMenu, CaptureArea, CaptureWindow, CaptureFullScreen, ScrollingCapture, RecordScreen,
        RecognizeText, ScanCode, PickColor, Ruler, Sticker, Upscale,
    ];

    public static HotkeyAction? Find(string id) => All.FirstOrDefault(a => a.Id == id);

    /// <summary>
    /// Whether <paramref name="combo"/> may be given to <paramref name="action"/>, and if not, a
    /// short sentence saying why. <paramref name="current"/> answers what each action holds now.
    /// </summary>
    public static string? Refusal(HotkeyCombo combo, HotkeyAction action, Func<HotkeyAction, HotkeyCombo?> current)
    {
        if (!MacKeyCodes.IsKnown(combo.KeyCode))
            return "OddSnap can't use that key for a shortcut. Pick a letter, digit or function key.";
        if (!combo.HasRequiredModifier && !MacKeyCodes.IsFunctionKey(combo.KeyCode))
            return "Add Control or Command, so the shortcut never swallows a typed character.";
        if (combo.IsSystemScreenshot)
            return "That shortcut belongs to the Mac's own screenshots. Pick different keys.";
        var other = All.FirstOrDefault(a => a.Id != action.Id && current(a) == combo);
        if (other is not null)
            return $"That shortcut is already used by {other.Title}. Pick different keys.";
        return null;
    }
}

/// <summary>
/// Decides whether a shortcut press starts its action. It runs on the press itself, so a
/// release that never arrives (remote sessions can drop it) cannot swallow the shortcut. A press
/// is ignored while a capture is already running, or when it repeats the same shortcut within
/// a fraction of a second (a doubled event).
/// </summary>
public sealed class HotkeyPressFilter
{
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromMilliseconds(400);

    private readonly Dictionary<string, TimeSpan> _lastAccepted = [];

    /// <summary>True when this press should run. <paramref name="now"/> is any steadily increasing clock.</summary>
    public bool ShouldRun(string actionId, bool busy, TimeSpan now)
    {
        if (busy)
            return false;
        if (_lastAccepted.TryGetValue(actionId, out var last) && now - last < RepeatWindow)
            return false;
        _lastAccepted[actionId] = now;
        return true;
    }
}
