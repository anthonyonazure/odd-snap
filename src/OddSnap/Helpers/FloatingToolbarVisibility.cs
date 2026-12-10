using OddSnap.Models;

namespace OddSnap.Helpers;

/// <summary>Why the floating capture toolbar's window is going away.</summary>
public enum FloatingToolbarCloseReason
{
    /// <summary>The person turned it off: tray item, Settings switch, shortcut, or "Close toolbar" on its menu.</summary>
    TurnedOff,

    /// <summary>OddSnap is quitting (tray Quit, the toolbar's Quit, Windows signing out or shutting down).</summary>
    AppClosing,
}

/// <summary>
/// The one rule for the toolbar's saved on/off state: it is on from the moment it is turned on
/// until someone turns it off. Quitting, signing out, shutting down, a crash, or pressing one of its
/// buttons never turns it off, so a toolbar that was showing comes back at the next start.
/// </summary>
public static class FloatingToolbarVisibility
{
    public static bool ShouldOpenAtStartup(FloatingToolbarSettings settings) => settings.Visible;

    public static void MarkOpened(FloatingToolbarSettings settings) => settings.Visible = true;

    /// <summary>Records a close; returns true when the saved state changed to off.</summary>
    public static bool ApplyClose(FloatingToolbarSettings settings, FloatingToolbarCloseReason reason)
    {
        if (reason != FloatingToolbarCloseReason.TurnedOff || !settings.Visible)
            return false;

        settings.Visible = false;
        return true;
    }
}
