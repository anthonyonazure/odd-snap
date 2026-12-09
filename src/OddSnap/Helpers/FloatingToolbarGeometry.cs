using System.Drawing;
using OddSnap.Models;

namespace OddSnap.Helpers;

/// <summary>A rectangle in device-independent pixels, relative to the toolbar's top-left corner.</summary>
public readonly record struct ToolbarBox(double X, double Y, double Width, double Height)
{
    public double CenterX => X + Width / 2;
    public double CenterY => Y + Height / 2;
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public bool Overlaps(ToolbarBox other)
        => X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;
}

/// <summary>Which part of the toolbar a resize drag started from.</summary>
public enum ToolbarResizeEdge
{
    None,
    Left,
    Top,
    Right,
    Bottom,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
    /// <summary>The rim of the dial: dragging it in or out changes the radius.</summary>
    Rim
}

/// <summary>The size knobs a person changes by resizing; one per layout.</summary>
public readonly record struct FloatingToolbarSizing(
    double StripButtonSize,
    double DialButtonSize,
    double PanelTileSize,
    int PanelColumns)
{
    public static FloatingToolbarSizing From(FloatingToolbarSettings settings)
        => new(settings.StripButtonSize, settings.DialButtonSize, settings.PanelTileSize, settings.PanelColumns);

    public void ApplyTo(FloatingToolbarSettings settings)
    {
        settings.StripButtonSize = StripButtonSize;
        settings.DialButtonSize = DialButtonSize;
        settings.PanelTileSize = PanelTileSize;
        settings.PanelColumns = PanelColumns;
    }
}

/// <param name="Handle">Strips: the grip at the start. Dial: the centre. Panel: the title area of the header.</param>
/// <param name="ButtonSize">Strip and dial button size, or the panel tile width.</param>
/// <param name="TileHeight">Panel tile height; equal to <paramref name="ButtonSize"/> otherwise.</param>
public sealed record FloatingToolbarLayoutResult(
    FloatingToolbarLayout Layout,
    double Width,
    double Height,
    IReadOnlyList<ToolbarBox> Buttons,
    ToolbarBox Handle,
    ToolbarBox? PinButton,
    ToolbarBox? MenuButton,
    double ButtonSize,
    double TileHeight,
    int Columns,
    int Rows,
    double CornerRadius,
    double ButtonCornerRadius,
    bool ShowTitle);

/// <summary>
/// Pure layout maths for the floating capture toolbar, kept free of WPF so it can be tested:
/// where each button goes for a layout, and how a resize drag maps back onto the size knobs.
/// </summary>
public static class FloatingToolbarGeometry
{
    public const double StripPadding = 6;
    public const double StripGap = 4;
    public const double DialPadding = 8;
    public const double DialGap = 6;
    public const double PanelPadding = 12;
    public const double PanelGap = 8;
    public const double PanelHeaderHeight = 28;
    public const double PanelHeaderGap = 8;
    public const double PanelTileAspect = 0.8;
    private const double PanelTitleMinWidth = 96;

    public static double StripHandleThickness(double buttonSize) => Math.Max(14, Math.Round(buttonSize * 0.4));

    public static double DialHandleSize(double buttonSize) => Math.Round(buttonSize * 1.15);

    public static double PanelTileHeight(double tileWidth) => Math.Round(tileWidth * PanelTileAspect);

    /// <summary>Lays out <paramref name="count"/> buttons, shrinking them if needed to stay inside the limits.</summary>
    public static FloatingToolbarLayoutResult Compute(
        FloatingToolbarLayout layout,
        int count,
        FloatingToolbarSizing sizing,
        double maxWidth = double.PositiveInfinity,
        double maxHeight = double.PositiveInfinity)
    {
        count = Math.Max(1, count);
        return layout switch
        {
            FloatingToolbarLayout.Vertical => ComputeStrip(vertical: true, count, FitStrip(true, count, sizing.StripButtonSize, maxWidth, maxHeight)),
            FloatingToolbarLayout.Dial => ComputeDial(count, FitDial(count, sizing.DialButtonSize, maxWidth, maxHeight)),
            FloatingToolbarLayout.Panel => ComputePanelFitted(count, sizing.PanelTileSize, sizing.PanelColumns, maxWidth, maxHeight),
            _ => ComputeStrip(vertical: false, count, FitStrip(false, count, sizing.StripButtonSize, maxWidth, maxHeight)),
        };
    }

    /// <summary>
    /// Turns a proposed window size from a resize drag into new size knobs. Strips change button
    /// size, the dial changes its radius (and with it the button size), and the panel reflows its
    /// columns from a side edge, its rows from the top or bottom, and its tile size from a corner.
    /// </summary>
    public static FloatingToolbarSizing Resize(
        FloatingToolbarLayout layout,
        int count,
        FloatingToolbarSizing sizing,
        ToolbarResizeEdge edge,
        double proposedWidth,
        double proposedHeight,
        double maxWidth = double.PositiveInfinity,
        double maxHeight = double.PositiveInfinity)
    {
        count = Math.Max(1, count);
        if (edge == ToolbarResizeEdge.None || !double.IsFinite(proposedWidth) || !double.IsFinite(proposedHeight))
            return sizing;

        switch (layout)
        {
            case FloatingToolbarLayout.Horizontal:
            case FloatingToolbarLayout.Vertical:
                {
                    bool vertical = layout == FloatingToolbarLayout.Vertical;
                    double fromWidth = vertical ? proposedWidth - 2 * StripPadding : BestStripSize(count, proposedWidth);
                    double fromHeight = vertical ? BestStripSize(count, proposedHeight) : proposedHeight - 2 * StripPadding;
                    double size = edge switch
                    {
                        ToolbarResizeEdge.Left or ToolbarResizeEdge.Right => fromWidth,
                        ToolbarResizeEdge.Top or ToolbarResizeEdge.Bottom => fromHeight,
                        _ => Math.Abs(fromWidth - sizing.StripButtonSize) >= Math.Abs(fromHeight - sizing.StripButtonSize) ? fromWidth : fromHeight,
                    };
                    size = ClampSize(size, FloatingToolbarSettings.MinStripButtonSize, FloatingToolbarSettings.MaxStripButtonSize);
                    size = FitStrip(vertical, count, size, maxWidth, maxHeight);
                    return sizing with { StripButtonSize = size };
                }

            case FloatingToolbarLayout.Dial:
                {
                    double target = edge switch
                    {
                        ToolbarResizeEdge.Left or ToolbarResizeEdge.Right => proposedWidth,
                        ToolbarResizeEdge.Top or ToolbarResizeEdge.Bottom => proposedHeight,
                        _ => Math.Max(proposedWidth, proposedHeight),
                    };
                    double size = BestDialSize(count, target);
                    size = FitDial(count, size, maxWidth, maxHeight);
                    return sizing with { DialButtonSize = size };
                }

            default:
                {
                    double tile = ClampSize(sizing.PanelTileSize, FloatingToolbarSettings.MinPanelTileSize, FloatingToolbarSettings.MaxPanelTileSize);
                    int columns = Math.Clamp(sizing.PanelColumns, 1, count);
                    switch (edge)
                    {
                        case ToolbarResizeEdge.Left:
                        case ToolbarResizeEdge.Right:
                            columns = (int)Math.Round((proposedWidth - 2 * PanelPadding + PanelGap) / (tile + PanelGap));
                            break;
                        case ToolbarResizeEdge.Top:
                        case ToolbarResizeEdge.Bottom:
                            {
                                double tileHeight = PanelTileHeight(tile);
                                double available = proposedHeight - 2 * PanelPadding - PanelHeaderHeight - PanelHeaderGap + PanelGap;
                                int rows = Math.Clamp((int)Math.Round(available / (tileHeight + PanelGap)), 1, count);
                                // Same number of rows: keep the columns, so grabbing the edge alone changes nothing.
                                if (rows != (int)Math.Ceiling(count / (double)columns))
                                    columns = (int)Math.Ceiling(count / (double)rows);
                                break;
                            }
                        default:
                            tile = (proposedWidth - 2 * PanelPadding - (columns - 1) * PanelGap) / columns;
                            break;
                    }

                    columns = Math.Clamp(columns, 1, count);
                    tile = ClampSize(tile, FloatingToolbarSettings.MinPanelTileSize, FloatingToolbarSettings.MaxPanelTileSize);
                    var fitted = ComputePanelFitted(count, tile, columns, maxWidth, maxHeight);
                    return sizing with { PanelTileSize = fitted.ButtonSize, PanelColumns = fitted.Columns };
                }
        }
    }

    private static FloatingToolbarLayoutResult ComputeStrip(bool vertical, int count, double size)
    {
        double handle = StripHandleThickness(size);
        double main = StripPadding + handle + StripGap + count * size + (count - 1) * StripGap + StripPadding;
        double cross = 2 * StripPadding + size;
        var buttons = new ToolbarBox[count];
        for (int i = 0; i < count; i++)
        {
            double along = StripPadding + handle + StripGap + i * (size + StripGap);
            buttons[i] = vertical
                ? new ToolbarBox(StripPadding, along, size, size)
                : new ToolbarBox(along, StripPadding, size, size);
        }

        var handleBox = vertical
            ? new ToolbarBox(StripPadding, StripPadding, size, handle)
            : new ToolbarBox(StripPadding, StripPadding, handle, size);
        return new FloatingToolbarLayoutResult(
            vertical ? FloatingToolbarLayout.Vertical : FloatingToolbarLayout.Horizontal,
            vertical ? cross : main,
            vertical ? main : cross,
            buttons,
            handleBox,
            null,
            null,
            size,
            size,
            vertical ? 1 : count,
            vertical ? count : 1,
            Math.Min(16, Math.Round(cross * 0.32)),
            Math.Round(size * 0.25),
            false);
    }

    private static double StripMainLength(int count, double size)
        => 2 * StripPadding + StripHandleThickness(size) + StripGap + count * size + (count - 1) * StripGap;

    private static double BestStripSize(int count, double proposedLength)
    {
        double best = FloatingToolbarSettings.MinStripButtonSize;
        double bestError = double.MaxValue;
        for (double size = FloatingToolbarSettings.MinStripButtonSize; size <= FloatingToolbarSettings.MaxStripButtonSize; size++)
        {
            double error = Math.Abs(StripMainLength(count, size) - proposedLength);
            if (error < bestError)
            {
                best = size;
                bestError = error;
            }
        }

        return best;
    }

    private static double FitStrip(bool vertical, int count, double size, double maxWidth, double maxHeight)
    {
        size = ClampSize(size, FloatingToolbarSettings.MinStripButtonSize, FloatingToolbarSettings.MaxStripButtonSize);
        double maxMain = vertical ? maxHeight : maxWidth;
        double maxCross = vertical ? maxWidth : maxHeight;
        while (size > FloatingToolbarSettings.MinStripButtonSize &&
               (StripMainLength(count, size) > maxMain || 2 * StripPadding + size > maxCross))
        {
            size = Math.Max(FloatingToolbarSettings.MinStripButtonSize, Math.Floor(size - 1));
        }

        return size;
    }

    /// <summary>Distance from the dial centre to each button centre: far enough that neighbours and the centre never touch.</summary>
    public static double DialRadius(int count, double size)
    {
        double aroundCentre = DialHandleSize(size) / 2 + DialGap + size / 2;
        if (count < 2)
            return aroundCentre;

        double neighbours = (size + DialGap) / (2 * Math.Sin(Math.PI / count));
        return Math.Max(aroundCentre, neighbours);
    }

    public static double DialDiameter(int count, double size) => 2 * DialRadius(count, size) + size + 2 * DialPadding;

    private static FloatingToolbarLayoutResult ComputeDial(int count, double size)
    {
        double radius = DialRadius(count, size);
        double diameter = 2 * radius + size + 2 * DialPadding;
        double centre = diameter / 2;
        var buttons = new ToolbarBox[count];
        for (int i = 0; i < count; i++)
        {
            double angle = -Math.PI / 2 + 2 * Math.PI * i / count;
            buttons[i] = new ToolbarBox(
                centre + radius * Math.Cos(angle) - size / 2,
                centre + radius * Math.Sin(angle) - size / 2,
                size,
                size);
        }

        double handle = DialHandleSize(size);
        return new FloatingToolbarLayoutResult(
            FloatingToolbarLayout.Dial,
            diameter,
            diameter,
            buttons,
            new ToolbarBox(centre - handle / 2, centre - handle / 2, handle, handle),
            null,
            null,
            size,
            size,
            count,
            1,
            diameter / 2,
            size / 2,
            false);
    }

    private static double BestDialSize(int count, double proposedDiameter)
    {
        double best = FloatingToolbarSettings.MinDialButtonSize;
        double bestError = double.MaxValue;
        for (double size = FloatingToolbarSettings.MinDialButtonSize; size <= FloatingToolbarSettings.MaxDialButtonSize; size++)
        {
            double error = Math.Abs(DialDiameter(count, size) - proposedDiameter);
            if (error < bestError)
            {
                best = size;
                bestError = error;
            }
        }

        return best;
    }

    private static double FitDial(int count, double size, double maxWidth, double maxHeight)
    {
        size = ClampSize(size, FloatingToolbarSettings.MinDialButtonSize, FloatingToolbarSettings.MaxDialButtonSize);
        double limit = Math.Min(maxWidth, maxHeight);
        while (size > FloatingToolbarSettings.MinDialButtonSize && DialDiameter(count, size) > limit)
            size = Math.Max(FloatingToolbarSettings.MinDialButtonSize, Math.Floor(size - 1));
        return size;
    }

    private static double PanelWidth(int columns, double tile) => 2 * PanelPadding + columns * tile + (columns - 1) * PanelGap;

    private static double PanelHeight(int rows, double tile)
        => 2 * PanelPadding + PanelHeaderHeight + PanelHeaderGap + rows * PanelTileHeight(tile) + (rows - 1) * PanelGap;

    private static FloatingToolbarLayoutResult ComputePanelFitted(int count, double tile, int columns, double maxWidth, double maxHeight)
    {
        tile = ClampSize(tile, FloatingToolbarSettings.MinPanelTileSize, FloatingToolbarSettings.MaxPanelTileSize);
        columns = Math.Clamp(columns, 1, count);

        // Too wide: fewer columns first, then smaller tiles.
        while (columns > 1 && PanelWidth(columns, tile) > maxWidth)
            columns--;
        while (tile > FloatingToolbarSettings.MinPanelTileSize && PanelWidth(columns, tile) > maxWidth)
            tile = Math.Max(FloatingToolbarSettings.MinPanelTileSize, Math.Floor(tile - 1));

        // Too tall: more columns while they still fit across, then smaller tiles.
        int Rows(int c) => (int)Math.Ceiling(count / (double)c);
        while (columns < count && PanelHeight(Rows(columns), tile) > maxHeight && PanelWidth(columns + 1, tile) <= maxWidth)
            columns++;
        while (tile > FloatingToolbarSettings.MinPanelTileSize && PanelHeight(Rows(columns), tile) > maxHeight)
            tile = Math.Max(FloatingToolbarSettings.MinPanelTileSize, Math.Floor(tile - 1));

        return ComputePanel(count, tile, columns);
    }

    private static FloatingToolbarLayoutResult ComputePanel(int count, double tile, int columns)
    {
        int rows = (int)Math.Ceiling(count / (double)columns);
        double tileHeight = PanelTileHeight(tile);
        double width = PanelWidth(columns, tile);
        double height = PanelHeight(rows, tile);
        double top = PanelPadding + PanelHeaderHeight + PanelHeaderGap;
        var buttons = new ToolbarBox[count];
        for (int i = 0; i < count; i++)
        {
            int row = i / columns;
            int column = i % columns;
            buttons[i] = new ToolbarBox(
                PanelPadding + column * (tile + PanelGap),
                top + row * (tileHeight + PanelGap),
                tile,
                tileHeight);
        }

        double headerButton = PanelHeaderHeight;
        var menu = new ToolbarBox(width - PanelPadding - headerButton, PanelPadding, headerButton, headerButton);
        var pin = new ToolbarBox(menu.X - 4 - headerButton, PanelPadding, headerButton, headerButton);
        var handle = new ToolbarBox(PanelPadding, PanelPadding, Math.Max(headerButton, pin.X - 4 - PanelPadding), PanelHeaderHeight);
        return new FloatingToolbarLayoutResult(
            FloatingToolbarLayout.Panel,
            width,
            height,
            buttons,
            handle,
            pin,
            menu,
            tile,
            tileHeight,
            columns,
            rows,
            16,
            Math.Min(12, Math.Round(tile * 0.125)),
            handle.Width >= PanelTitleMinWidth);
    }

    private static double ClampSize(double value, double min, double max)
        => double.IsFinite(value) ? Math.Clamp(Math.Round(value), min, max) : min;
}

/// <summary>One monitor, in physical screen pixels.</summary>
public readonly record struct ToolbarMonitor(string DeviceName, Rectangle Bounds, Rectangle WorkArea, bool IsPrimary);

/// <summary>Chooses where the toolbar opens, and brings it back when its monitor is gone.</summary>
public static class FloatingToolbarPlacement
{
    /// <summary>Gap from the top of the work area when the toolbar has no saved place.</summary>
    public const int DefaultTopMargin = 24;

    /// <summary>
    /// Returns the top-left corner, in physical pixels, for a toolbar of <paramref name="size"/>.
    /// A saved spot that still shows enough of the toolbar on some monitor is kept (nudged fully on
    /// screen); otherwise the toolbar goes to the top centre of its old monitor if that is still
    /// connected, or of the primary monitor.
    /// </summary>
    public static Point Resolve(int? savedX, int? savedY, string? savedDevice, Size size, IReadOnlyList<ToolbarMonitor> monitors)
    {
        if (monitors.Count == 0)
            return new Point(savedX ?? 0, savedY ?? 0);

        if (savedX is { } x && savedY is { } y)
        {
            var saved = new Rectangle(x, y, Math.Max(1, size.Width), Math.Max(1, size.Height));
            var best = MostOverlapping(saved, monitors, out long overlap);
            if (best is { } monitor && IsVisibleEnough(saved, overlap))
                return ClampInto(saved, monitor.WorkArea);
        }

        int homeIndex = savedDevice is null
            ? -1
            : IndexOf(monitors, m => string.Equals(m.DeviceName, savedDevice, StringComparison.OrdinalIgnoreCase));
        if (homeIndex < 0)
            homeIndex = IndexOf(monitors, m => m.IsPrimary);
        if (homeIndex < 0)
            homeIndex = 0;

        return DefaultPosition(size, monitors[homeIndex].WorkArea);
    }

    private static int IndexOf(IReadOnlyList<ToolbarMonitor> monitors, Func<ToolbarMonitor, bool> match)
    {
        for (int i = 0; i < monitors.Count; i++)
        {
            if (match(monitors[i]))
                return i;
        }

        return -1;
    }

    public static Point DefaultPosition(Size size, Rectangle workArea)
    {
        var rect = new Rectangle(
            workArea.Left + (workArea.Width - size.Width) / 2,
            workArea.Top + DefaultTopMargin,
            size.Width,
            size.Height);
        return ClampInto(rect, workArea);
    }

    /// <summary>Moves <paramref name="rect"/> the least distance that puts it inside <paramref name="workArea"/>.</summary>
    public static Point ClampInto(Rectangle rect, Rectangle workArea)
    {
        int x = rect.Width >= workArea.Width
            ? workArea.Left
            : Math.Clamp(rect.Left, workArea.Left, workArea.Right - rect.Width);
        int y = rect.Height >= workArea.Height
            ? workArea.Top
            : Math.Clamp(rect.Top, workArea.Top, workArea.Bottom - rect.Height);
        return new Point(x, y);
    }

    public static ToolbarMonitor? MostOverlapping(Rectangle rect, IReadOnlyList<ToolbarMonitor> monitors, out long overlap)
    {
        ToolbarMonitor? best = null;
        overlap = 0;
        foreach (var monitor in monitors)
        {
            var shared = Rectangle.Intersect(rect, monitor.WorkArea);
            long area = shared.IsEmpty ? 0 : (long)shared.Width * shared.Height;
            if (area > overlap)
            {
                overlap = area;
                best = monitor;
            }
        }

        return best;
    }

    /// <summary>At least a quarter of the toolbar must be on screen to keep its saved spot.</summary>
    private static bool IsVisibleEnough(Rectangle rect, long overlap)
        => overlap > 0 && overlap * 4 >= (long)rect.Width * rect.Height;
}
