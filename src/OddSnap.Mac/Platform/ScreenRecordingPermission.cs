using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OddSnap.Mac.Platform;

internal interface IScreenRecordingPermission
{
    /// <summary>True when macOS lets OddSnap read other apps' windows.</summary>
    bool IsGranted();

    /// <summary>
    /// Asks macOS to show its Screen Recording prompt. The prompt only appears the first time;
    /// after a refusal the system just returns false, so the caller should offer System Settings.
    /// </summary>
    bool Request();

    void OpenSystemSettings();
}

/// <summary>
/// Checks the Screen Recording grant on first use of a capture, never at launch, the same way
/// Snapcraft does: a silent preflight, then the system prompt when it is missing.
/// </summary>
internal sealed partial class ScreenRecordingPermission : IScreenRecordingPermission
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string PaneUrl = "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture";

    [LibraryImport(CoreGraphics)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool CGPreflightScreenCaptureAccess();

    [LibraryImport(CoreGraphics)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool CGRequestScreenCaptureAccess();

    public bool IsGranted() => CGPreflightScreenCaptureAccess();

    public bool Request() => CGRequestScreenCaptureAccess();

    public void OpenSystemSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("/usr/bin/open", PaneUrl) { UseShellExecute = false })?.Dispose();
        }
        catch (Exception ex)
        {
            MacLog.Warn("permission.open-settings", ex.Message);
        }
    }
}
