using System.Runtime.InteropServices;

namespace OddSnap.Mac.Platform;

internal interface IDisplayLocator
{
    /// <summary>
    /// The 1-based display number (screencapture's -D) of the display under the pointer, or null
    /// when it cannot be told, in which case the main display is used.
    /// </summary>
    int? DisplayNumberUnderPointer();
}

/// <summary>
/// Finds the display under the pointer with CoreGraphics. screencapture numbers displays in the
/// order of CoreGraphics' active display list, which always starts with the main display.
/// </summary>
internal sealed unsafe partial class DisplayLocator : IDisplayLocator
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [StructLayout(LayoutKind.Sequential)]
    private struct CGPoint
    {
        public double X;
        public double Y;
    }

    [LibraryImport(CoreGraphics)]
    private static partial IntPtr CGEventCreate(IntPtr source);

    [LibraryImport(CoreGraphics)]
    private static partial CGPoint CGEventGetLocation(IntPtr evt);

    [LibraryImport(CoreGraphics)]
    private static partial int CGGetDisplaysWithPoint(CGPoint point, uint maxDisplays, uint* displays, uint* matchingCount);

    [LibraryImport(CoreGraphics)]
    private static partial int CGGetActiveDisplayList(uint maxDisplays, uint* displays, uint* displayCount);

    [LibraryImport(CoreFoundation)]
    private static partial void CFRelease(IntPtr cf);

    public int? DisplayNumberUnderPointer()
    {
        try
        {
            var evt = CGEventCreate(IntPtr.Zero);
            if (evt == IntPtr.Zero)
                return null;
            CGPoint location;
            try
            {
                location = CGEventGetLocation(evt);
            }
            finally
            {
                CFRelease(evt);
            }

            uint underPointer = 0;
            uint matches = 0;
            if (CGGetDisplaysWithPoint(location, 1, &underPointer, &matches) != 0 || matches == 0)
                return null;

            const int Max = 32;
            var active = stackalloc uint[Max];
            uint count = 0;
            if (CGGetActiveDisplayList(Max, active, &count) != 0)
                return null;

            var list = new uint[count];
            for (var i = 0; i < count; i++)
                list[i] = active[i];
            return DisplayNumberFor(underPointer, list);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The 1-based position of <paramref name="displayId"/> in <paramref name="activeDisplays"/>, or null.</summary>
    internal static int? DisplayNumberFor(uint displayId, IReadOnlyList<uint> activeDisplays)
    {
        for (var i = 0; i < activeDisplays.Count; i++)
        {
            if (activeDisplays[i] == displayId)
                return i + 1;
        }

        return null;
    }
}
