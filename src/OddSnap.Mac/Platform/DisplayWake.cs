using System.Runtime.InteropServices;

namespace OddSnap.Mac.Platform;

/// <summary>Waits for the main display to be awake before the UI starts.</summary>
internal static partial class DisplayWake
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    [LibraryImport(CoreGraphics)]
    private static partial uint CGMainDisplayID();

    [LibraryImport(CoreGraphics)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool CGDisplayIsAsleep(uint display);

    public static void WaitUntilAwake(TimeSpan limit)
    {
        try
        {
            var waited = TimeSpan.Zero;
            var step = TimeSpan.FromSeconds(2);
            var logged = false;
            while (CGDisplayIsAsleep(CGMainDisplayID()) && waited < limit)
            {
                if (!logged)
                {
                    MacLog.Info("startup", "The display is asleep; waiting for it to wake before opening the menu bar icon.");
                    logged = true;
                }

                Thread.Sleep(step);
                waited += step;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }
}
