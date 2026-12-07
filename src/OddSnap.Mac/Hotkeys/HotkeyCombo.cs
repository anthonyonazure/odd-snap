using System.Text.Json.Serialization;

namespace OddSnap.Mac.Hotkeys;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Control = 1 << 0,
    Option = 1 << 1,
    Shift = 1 << 2,
    Command = 1 << 3
}

/// <summary>
/// A key plus modifiers as plain values. <see cref="KeyCode"/> is the macOS virtual key code
/// (kVK_*), the same number Carbon's hotkey API takes, so it does not depend on keyboard layout.
/// </summary>
public sealed record HotkeyCombo(int KeyCode, HotkeyModifiers Modifiers)
{
    // Carbon modifier bits (Events.h).
    private const uint CmdKey = 0x0100;
    private const uint ShiftKey = 0x0200;
    private const uint OptionKey = 0x0800;
    private const uint ControlKey = 0x1000;

    [JsonIgnore]
    public uint CarbonModifiers
    {
        get
        {
            uint value = 0;
            if (Modifiers.HasFlag(HotkeyModifiers.Command)) value |= CmdKey;
            if (Modifiers.HasFlag(HotkeyModifiers.Shift)) value |= ShiftKey;
            if (Modifiers.HasFlag(HotkeyModifiers.Option)) value |= OptionKey;
            if (Modifiers.HasFlag(HotkeyModifiers.Control)) value |= ControlKey;
            return value;
        }
    }

    /// <summary>The shortcut the way macOS menus show it, for example ⌃⌥4.</summary>
    [JsonIgnore]
    public string Display
    {
        get
        {
            var text = "";
            // Apple's order: Control, Option, Shift, Command.
            if (Modifiers.HasFlag(HotkeyModifiers.Control)) text += "⌃";
            if (Modifiers.HasFlag(HotkeyModifiers.Option)) text += "⌥";
            if (Modifiers.HasFlag(HotkeyModifiers.Shift)) text += "⇧";
            if (Modifiers.HasFlag(HotkeyModifiers.Command)) text += "⌘";
            return text + MacKeyCodes.Name(KeyCode);
        }
    }

    /// <summary>Command Shift 3, 4 or 5: the Mac's own screenshot shortcuts, which OddSnap leaves alone.</summary>
    [JsonIgnore]
    public bool IsSystemScreenshot =>
        (Modifiers & ~HotkeyModifiers.Control) == (HotkeyModifiers.Command | HotkeyModifiers.Shift)
        && KeyCode is MacKeyCodes.Digit3 or MacKeyCodes.Digit4 or MacKeyCodes.Digit5;

    /// <summary>
    /// A global shortcut must hold Control or Command. Option and Shift alone type characters on
    /// Mac keyboard layouts, and a global hotkey would swallow them everywhere.
    /// </summary>
    [JsonIgnore]
    public bool HasRequiredModifier => Modifiers.HasFlag(HotkeyModifiers.Control) || Modifiers.HasFlag(HotkeyModifiers.Command);

    public override string ToString() => Display;
}
