# Capture toolbar appearance and focused-window selection

Settings → Capture toolbar now includes **Toolbar colour**, **Choose custom colour…**, and
**Background transparency**. Colour choices are Default, Blue, Green, Purple, Light, Dark,
Custom and Match Windows. Match Windows reads the Windows accent through UISettings and
listens for colour changes. Both the toolbar and settings preview dispatch notifications
to their owning UI thread and unsubscribe on closure. Transparency ranges from 0% to 65%:
the entire background, including behind resting buttons and the title, stays at least 35%
opaque and hit-testable. Resting controls have no separate solid tile. Icons and labels stay
fully opaque with a thin contrasting outline whenever the background is see-through. The
outline follows glyph alpha using one-pixel shadows in both axes; it never fills a tile.
The same scoped palette serves horizontal, vertical, dial and panel layouts. The default
colour at zero transparency preserves the existing theme. High contrast uses opaque Windows
system colours instead of the custom palette. No window-level Opacity is applied.

White foreground is preferred whenever it reaches 4.5:1 against the chosen colour (including
Windows blue #0078D4); otherwise the higher-contrast black/white choice is used. Hover and
pressed controls may show a tile, with colours moving away from that foreground. Interaction outlines distinguish
hover, pressed and disabled controls, including in high contrast. Floating buttons deliberately
remain non-focusable so clicking them does not steal the capture target. Settings controls retain
the normal keyboard focus visuals. Capture exclusion, topmost, drag and resize code is retained.

The annotation toolbar shown inside a capture is independently painted WinForms/GDI chrome,
not the floating toolbar's WPF resource scope. It intentionally retains its existing theme.

Settings → Capture → **Capture windows that are not in focus** defaults to on. Turning it off
records the last real application HWND before hiding capture controls or starting the delay/overlay.
Foreground events are tracked from startup, before Settings or tray UI opens. OddSnap's own
windows, the taskbar, desktop and shell launch/search surfaces do not replace that application.
For explorer.exe, only CabinetWClass and ExploreWClass (File Explorer) count as applications;
every other Explorer-owned surface is excluded, including hidden-icons overflow and task switching.
Invisible, minimised and DWM-cloaked windows are ineligible. If the remembered application is
minimised at request time, the result is no eligible window, not a fallback to older history.
If Settings is active, the application used before Settings remains the target. If no valid
application has been observed (or it has closed), no window is eligible; area dragging and
cancel still work. Switching applications during a countdown does not change the saved target.
Only that window is eligible in the frozen window snapshot. Other windows still occlude it;
the detector does not search through them. Until the snapshot is ready there is no live fallback
in this mode. Clicking an ineligible window restores the visible, usable selection toolbar;
dragging an area is unchanged.
Window detection Off and editing/redaction safeguards keep their existing behavior.

Persistence uses `CaptureUnfocusedWindows` and `FloatingToolbar.Colour`, `CustomColour`,
`BackgroundOpacity` in the existing settings file. No migration is necessary.

## Verification

Windows CI runs the changed behavior tests first, then the remaining tests without repeating them.
Rendering uses its own Windows runner so synthetic mouse input cannot affect the native capture
tests' foreground-window eligibility in a subsequent test process.
The toolbar fixture opens actual WPF windows on the disposable runner, verifies nonactivation,
capture exclusion and topmost state, and renders their laid-out visual trees with RenderTargetBitmap.
The PNGs are composited on white, black and a busy coloured pattern; these are WPF renders, not
desktop screen grabs. They cover all four layouts, default/blue/light/custom/Windows colours,
and 0%, 32.5% (half the maximum), 65% transparency. Pixel assertions check the same background
alpha inside every action button, and visual-tree checks verify content outlines. Mouse input on the runner exercises hover and pressed states;
disabled-state renders are also saved for every layout. A background-thread notification exercises the real subscribers.
High-contrast resource selection is checked by supplying the high-contrast flag to the palette;
this does not toggle the runner's actual Windows accessibility setting.

Native tests check focused-only hover, blocked clicks, eligible clicks, default other-window
selection, no-snapshot behavior, focus changes, a closed target, and unchanged dragged areas.
The overlay is shown with its real toolbar: rejected window/desktop clicks preserve it, later
drag/click selection works, and its cancel button still works when no window is eligible.
CI first runs that regression against reviewed head edccbed and requires the expected failure.
Launch tests use external application processes, the actual shortcut/floating-toolbar callbacks,
tray click callback and a shown tray menu invoked through WPF automation, with Settings open and
closed. They exercise the real countdown completion with acquisition replaced by observation.
Classification tables cover Explorer shell surfaces, File Explorer, other shell processes and
unavailable window states. Native tests also retain File Explorer as a remembered, hit-selectable
target through a Settings-open tray menu, and invalidate a minimised target. The fixture tries the
runner's exposed hidden-icons accessibility action once per tray route when available and logs
whether a real overflow window was exercised; it does not force mouse input or taskbar changes.
Shell launch tests use their own Windows runner because opening Explorer changes foreground
eligibility for later test processes on that desktop.
Existing geometry and independent-window capture tests remain part of the full suite.

Manual acceptance remains for physical drag/resize gestures, actual Windows accent/high-contrast
changes, mixed DPI/multiple monitors, and the installed upgrade on Anthony's Windows machine.
Neither the Mac desktop nor the Cloud PC is used for verification.
