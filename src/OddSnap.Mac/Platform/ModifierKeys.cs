using System.Runtime.InteropServices;

namespace OddSnap.Mac.Platform;

/// <summary>Reads whether Control, Option, Shift or Command are held right now.</summary>
internal static partial class ModifierKeys
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const int CombinedSessionState = 0;
    private const ulong ShiftMask = 0x20000;
    private const ulong ControlMask = 0x40000;
    private const ulong OptionMask = 0x80000;
    private const ulong CommandMask = 0x100000;
    private const ulong AnyModifier = ShiftMask | ControlMask | OptionMask | CommandMask;

    [LibraryImport(CoreGraphics)]
    private static partial ulong CGEventSourceFlagsState(int stateId);

    public static bool AnyHeld()
    {
        try
        {
            return (CGEventSourceFlagsState(CombinedSessionState) & AnyModifier) != 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Returns once no modifier key is held, or after <paramref name="limit"/>.</summary>
    public static void WaitUntilReleased(TimeSpan limit)
    {
        var deadline = Environment.TickCount64 + (long)limit.TotalMilliseconds;
        while (AnyHeld() && Environment.TickCount64 < deadline)
            Thread.Sleep(20);
    }
}
