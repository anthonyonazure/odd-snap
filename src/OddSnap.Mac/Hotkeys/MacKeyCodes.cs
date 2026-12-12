using Avalonia.Input;

namespace OddSnap.Mac.Hotkeys;

/// <summary>macOS virtual key codes (kVK_* in HIToolbox/Events.h) for the keys a shortcut may use.</summary>
public static class MacKeyCodes
{
    public const int Digit2 = 0x13;
    public const int Digit3 = 0x14;
    public const int Digit4 = 0x15;
    public const int Digit5 = 0x17;
    public const int Escape = 0x35;
    public const int Delete = 0x33;
    public const int ForwardDelete = 0x75;
    public const int Tab = 0x30;

    private static readonly (PhysicalKey Physical, int Code, string Name)[] Table =
    [
        (PhysicalKey.A, 0x00, "A"), (PhysicalKey.S, 0x01, "S"), (PhysicalKey.D, 0x02, "D"),
        (PhysicalKey.F, 0x03, "F"), (PhysicalKey.H, 0x04, "H"), (PhysicalKey.G, 0x05, "G"),
        (PhysicalKey.Z, 0x06, "Z"), (PhysicalKey.X, 0x07, "X"), (PhysicalKey.C, 0x08, "C"),
        (PhysicalKey.V, 0x09, "V"), (PhysicalKey.B, 0x0B, "B"), (PhysicalKey.Q, 0x0C, "Q"),
        (PhysicalKey.W, 0x0D, "W"), (PhysicalKey.E, 0x0E, "E"), (PhysicalKey.R, 0x0F, "R"),
        (PhysicalKey.Y, 0x10, "Y"), (PhysicalKey.T, 0x11, "T"), (PhysicalKey.Digit1, 0x12, "1"),
        (PhysicalKey.Digit2, 0x13, "2"), (PhysicalKey.Digit3, 0x14, "3"), (PhysicalKey.Digit4, 0x15, "4"),
        (PhysicalKey.Digit6, 0x16, "6"), (PhysicalKey.Digit5, 0x17, "5"), (PhysicalKey.Equal, 0x18, "="),
        (PhysicalKey.Digit9, 0x19, "9"), (PhysicalKey.Digit7, 0x1A, "7"), (PhysicalKey.Minus, 0x1B, "-"),
        (PhysicalKey.Digit8, 0x1C, "8"), (PhysicalKey.Digit0, 0x1D, "0"), (PhysicalKey.BracketRight, 0x1E, "]"),
        (PhysicalKey.O, 0x1F, "O"), (PhysicalKey.U, 0x20, "U"), (PhysicalKey.BracketLeft, 0x21, "["),
        (PhysicalKey.I, 0x22, "I"), (PhysicalKey.P, 0x23, "P"), (PhysicalKey.L, 0x25, "L"),
        (PhysicalKey.J, 0x26, "J"), (PhysicalKey.Quote, 0x27, "'"), (PhysicalKey.K, 0x28, "K"),
        (PhysicalKey.Semicolon, 0x29, ";"), (PhysicalKey.Backslash, 0x2A, "\\"), (PhysicalKey.Comma, 0x2B, ","),
        (PhysicalKey.Slash, 0x2C, "/"), (PhysicalKey.N, 0x2D, "N"), (PhysicalKey.M, 0x2E, "M"),
        (PhysicalKey.Period, 0x2F, "."), (PhysicalKey.Space, 0x31, "Space"), (PhysicalKey.Backquote, 0x32, "`"),
        (PhysicalKey.F1, 0x7A, "F1"), (PhysicalKey.F2, 0x78, "F2"), (PhysicalKey.F3, 0x63, "F3"),
        (PhysicalKey.F4, 0x76, "F4"), (PhysicalKey.F5, 0x60, "F5"), (PhysicalKey.F6, 0x61, "F6"),
        (PhysicalKey.F7, 0x62, "F7"), (PhysicalKey.F8, 0x64, "F8"), (PhysicalKey.F9, 0x65, "F9"),
        (PhysicalKey.F10, 0x6D, "F10"), (PhysicalKey.F11, 0x67, "F11"), (PhysicalKey.F12, 0x6F, "F12"),
        (PhysicalKey.ArrowLeft, 0x7B, "←"), (PhysicalKey.ArrowRight, 0x7C, "→"),
        (PhysicalKey.ArrowDown, 0x7D, "↓"), (PhysicalKey.ArrowUp, 0x7E, "↑"),
        (PhysicalKey.Home, 0x73, "Home"), (PhysicalKey.End, 0x77, "End"),
        (PhysicalKey.PageUp, 0x74, "Page Up"), (PhysicalKey.PageDown, 0x79, "Page Down"),
    ];

    private static readonly Dictionary<PhysicalKey, int> ByPhysical = Table.ToDictionary(t => t.Physical, t => t.Code);
    private static readonly Dictionary<int, string> Names = Table.ToDictionary(t => t.Code, t => t.Name);
    private static readonly Dictionary<int, PhysicalKey> ByCode = Table.ToDictionary(t => t.Code, t => t.Physical);

    /// <summary>The key code for a physical key, or null when OddSnap does not offer it for shortcuts.</summary>
    public static int? FromPhysicalKey(PhysicalKey key) => ByPhysical.TryGetValue(key, out var code) ? code : null;

    public static PhysicalKey? ToPhysicalKey(int keyCode) => ByCode.TryGetValue(keyCode, out var key) ? key : null;

    public static string Name(int keyCode) => Names.TryGetValue(keyCode, out var name) ? name : $"Key {keyCode}";

    public static bool IsKnown(int keyCode) => Names.ContainsKey(keyCode);

    public static bool IsFunctionKey(int keyCode) =>
        Names.TryGetValue(keyCode, out var name) && name.Length >= 2 && name[0] == 'F' && char.IsDigit(name[1]);
}
