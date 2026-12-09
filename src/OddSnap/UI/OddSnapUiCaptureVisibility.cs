using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Interop;
using OddSnap.Capture;

namespace OddSnap.UI;

/// <summary>
/// Controls whether OddSnap's WPF windows are visible to screen-capture APIs. Windows 10 2004+
/// honors <c>WDA_EXCLUDEFROMCAPTURE</c>; OddSnap's capture pipeline also temporarily hides tracked
/// windows as a fallback for older or incompatible capture paths.
/// </summary>
internal static class OddSnapUiCaptureVisibility
{
    private sealed class TrackingMarker
    {
    }

    private static readonly ConditionalWeakTable<Window, TrackingMarker> TrackedWindows = new();
    private static readonly ConditionalWeakTable<Window, TrackingMarker> AlwaysExcludedWindows = new();
    private static bool _showInScreenshots = true;

    public static bool ShowInScreenshots => Volatile.Read(ref _showInScreenshots);

    public static void SetShowInScreenshots(bool show)
    {
        var app = Application.Current;
        if (app is not null && !app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.Invoke(() => SetShowInScreenshots(show));
            return;
        }

        Volatile.Write(ref _showInScreenshots, show);
        if (app is null)
            return;

        foreach (Window window in app.Windows)
            Track(window);
    }

    /// <summary>
    /// Keeps <paramref name="window"/> out of every capture, whatever the "show OddSnap in
    /// screenshots" preference says. Used by the floating capture toolbar.
    /// </summary>
    public static void TrackAlwaysExcluded(Window window)
    {
        AlwaysExcludedWindows.AddOrUpdate(window, new TrackingMarker());
        Track(window);
    }

    /// <summary>Lets a window opened with <see cref="TrackAlwaysExcluded"/> follow the preference again (photos only).</summary>
    public static void StopAlwaysExcluding(Window window)
    {
        AlwaysExcludedWindows.Remove(window);
        Track(window);
    }

    /// <summary>Tracks a top-level OddSnap window and applies the current capture preference.</summary>
    public static void Track(Window window)
    {
        if (!TrackedWindows.TryAdd(window, new TrackingMarker()))
        {
            ApplyCurrentSetting(window);
            return;
        }

        window.SourceInitialized += (_, _) => ApplyCurrentSetting(window);
        window.Closed += (_, _) => StopTracking(window);
        ApplyCurrentSetting(window);
    }

    private static void ApplyCurrentSetting(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero)
            CaptureWindowExclusion.SetExcluded(handle, excluded: ShouldExclude(ShowInScreenshots, AlwaysExcludedWindows.TryGetValue(window, out _)));
    }

    internal static bool ShouldExclude(bool showInScreenshots) => !showInScreenshots;

    internal static bool ShouldExclude(bool showInScreenshots, bool alwaysExcluded) => alwaysExcluded || !showInScreenshots;

    private static void StopTracking(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero)
            CaptureWindowExclusion.SetExcluded(handle, excluded: false);

        TrackedWindows.Remove(window);
        AlwaysExcludedWindows.Remove(window);
    }
}
