using Avalonia;
using OddSnap.Mac.Capture;

namespace OddSnap.Mac.UI;

/// <summary>
/// Places OddSnap's windows relative to a capture's place on screen. A capture's place is in
/// global points from the top left of the main display; Avalonia places windows in each screen's
/// pixels, which are its points times its scaling. Pure, so the arithmetic is covered by tests.
/// </summary>
internal static class ScreenPlacement
{
    /// <summary>A screen as Avalonia reports it: bounds and working area in pixels, and its scaling.</summary>
    internal readonly record struct ScreenInfo(PixelRect Bounds, PixelRect WorkingArea, double Scaling);

    /// <summary>Points around a window: the gap from the capture, and the margin kept from the screen's edges.</summary>
    internal const double Gap = 10;
    internal const double Margin = 8;

    /// <summary>
    /// The top-left pixel for a window <paramref name="width"/> by <paramref name="height"/> points,
    /// centred just under the captured area, or just above it when there is no room below. Null when
    /// neither fits (a capture as tall as the screen), so the caller uses the corner instead.
    /// </summary>
    internal static PixelPoint? UnderArea(CaptureArea area, IReadOnlyList<ScreenInfo> screens, double width, double height)
    {
        if (ScreenFor(area, screens) is not { } screen)
            return null;
        var work = InPoints(screen.WorkingArea, screen.Scaling);
        var x = Math.Max(work.X + Margin, Math.Min(area.MidX - (width / 2), work.Right - width - Margin));
        var y = area.Bottom + Gap;
        if (y + height > work.Bottom - Margin)
        {
            y = area.Y - Gap - height;
            if (y < work.Y + Margin)
                return null;
        }

        return ToPixels(x, y, screen.Scaling);
    }

    /// <summary>The top-left pixel for a window placed exactly over the captured area, kept on its screen.</summary>
    internal static PixelPoint? AtArea(CaptureArea area, IReadOnlyList<ScreenInfo> screens, double width, double height)
    {
        if (ScreenFor(area, screens) is not { } screen)
            return null;
        var work = InPoints(screen.WorkingArea, screen.Scaling);
        var x = Math.Max(work.X, Math.Min(area.X, work.Right - width));
        var y = Math.Max(work.Y, Math.Min(area.Y, work.Bottom - height));
        return ToPixels(x, y, screen.Scaling);
    }

    /// <summary>The screen holding the area's centre, or else the one it overlaps most.</summary>
    internal static ScreenInfo? ScreenFor(CaptureArea area, IReadOnlyList<ScreenInfo> screens)
    {
        var centre = new Point(area.MidX, area.Y + (area.Height / 2));
        foreach (var screen in screens)
        {
            if (InPoints(screen.Bounds, screen.Scaling).Contains(centre))
                return screen;
        }

        var box = new Rect(area.X, area.Y, area.Width, area.Height);
        ScreenInfo? best = null;
        var bestOverlap = 0.0;
        foreach (var screen in screens)
        {
            var overlap = InPoints(screen.Bounds, screen.Scaling).Intersect(box);
            if (overlap.Width * overlap.Height > bestOverlap)
            {
                bestOverlap = overlap.Width * overlap.Height;
                best = screen;
            }
        }

        return best;
    }

    internal static Rect InPoints(PixelRect pixels, double scaling)
    {
        var s = scaling > 0 ? scaling : 1;
        return new Rect(pixels.X / s, pixels.Y / s, pixels.Width / s, pixels.Height / s);
    }

    private static PixelPoint ToPixels(double x, double y, double scaling) =>
        new((int)Math.Round(x * scaling), (int)Math.Round(y * scaling));
}
