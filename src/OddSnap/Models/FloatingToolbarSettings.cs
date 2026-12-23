namespace OddSnap.Models;

/// <summary>How the floating capture toolbar arranges its buttons.</summary>
public enum FloatingToolbarLayout
{
    Horizontal,
    Vertical,
    Dial,
    Panel
}

public enum ToolbarColour { Default, Blue, Green, Purple, Light, Dark, Custom, Windows }

/// <summary>
/// State of the floating capture toolbar: whether it is open, how it looks, which buttons it
/// carries, and where it sits. Sizes are in device-independent pixels; the position is in
/// physical screen pixels so it survives mixed display scaling.
/// </summary>
public sealed class FloatingToolbarSettings
{
    public const double MinStripButtonSize = 28;
    public const double MaxStripButtonSize = 72;
    public const double DefaultStripButtonSize = 40;
    public const double MinDialButtonSize = 32;
    public const double MaxDialButtonSize = 64;
    public const double DefaultDialButtonSize = 40;
    public const double MinPanelTileSize = 72;
    public const double MaxPanelTileSize = 128;
    public const double DefaultPanelTileSize = 96;
    public const int DefaultPanelColumns = 3;

    /// <summary>Turned on: open now and reopened at the next start, until someone turns it off.</summary>
    public bool Visible { get; set; }

    public ToolbarColour Colour { get; set; }
    public string CustomColour { get; set; } = "#0078D4";
    public double BackgroundOpacity { get; set; } = 1;
    public const double MinimumBackgroundOpacity = 0.35;

    /// <summary>Pinned: locked where it was put (no drag, no resize).</summary>
    public bool Pinned { get; set; }

    /// <summary>Keeps the toolbar above other windows.</summary>
    public bool AlwaysOnTop { get; set; } = true;

    public FloatingToolbarLayout Layout { get; set; } = FloatingToolbarLayout.Horizontal;

    /// <summary>Button ids in display order; null means the default set.</summary>
    public List<string>? ButtonIds { get; set; }

    public double StripButtonSize { get; set; } = DefaultStripButtonSize;
    public double DialButtonSize { get; set; } = DefaultDialButtonSize;
    public double PanelTileSize { get; set; } = DefaultPanelTileSize;
    public int PanelColumns { get; set; } = DefaultPanelColumns;

    /// <summary>Top-left corner in physical screen pixels; null until the toolbar is first placed.</summary>
    public int? PositionX { get; set; }
    public int? PositionY { get; set; }

    /// <summary>Device name of the monitor the toolbar was on (for example \\.\DISPLAY2).</summary>
    public string? MonitorDevice { get; set; }

    public void ResetSizeAndPosition()
    {
        StripButtonSize = DefaultStripButtonSize;
        DialButtonSize = DefaultDialButtonSize;
        PanelTileSize = DefaultPanelTileSize;
        PanelColumns = DefaultPanelColumns;
        PositionX = null;
        PositionY = null;
        MonitorDevice = null;
    }

    /// <summary>Repairs values from an older or hand-edited settings file.</summary>
    public static FloatingToolbarSettings Normalize(FloatingToolbarSettings? settings)
    {
        settings ??= new FloatingToolbarSettings();
        if (!Enum.IsDefined(settings.Layout))
            settings.Layout = FloatingToolbarLayout.Horizontal;
        if (!Enum.IsDefined(settings.Colour)) settings.Colour = ToolbarColour.Default;
        if (settings.CustomColour is null || !System.Text.RegularExpressions.Regex.IsMatch(settings.CustomColour, "^#[0-9a-fA-F]{6}$"))
            settings.CustomColour = "#0078D4";
        settings.BackgroundOpacity = double.IsFinite(settings.BackgroundOpacity)
            ? Math.Clamp(settings.BackgroundOpacity, MinimumBackgroundOpacity, 1) : 1;
        settings.StripButtonSize = Clamp(settings.StripButtonSize, MinStripButtonSize, MaxStripButtonSize, DefaultStripButtonSize);
        settings.DialButtonSize = Clamp(settings.DialButtonSize, MinDialButtonSize, MaxDialButtonSize, DefaultDialButtonSize);
        settings.PanelTileSize = Clamp(settings.PanelTileSize, MinPanelTileSize, MaxPanelTileSize, DefaultPanelTileSize);
        settings.PanelColumns = settings.PanelColumns <= 0 ? DefaultPanelColumns : Math.Min(settings.PanelColumns, 64);
        settings.ButtonIds = Helpers.FloatingToolbarActions.NormalizeIds(settings.ButtonIds);
        if (settings.PositionX is null || settings.PositionY is null)
        {
            settings.PositionX = null;
            settings.PositionY = null;
        }

        return settings;
    }

    private static double Clamp(double value, double min, double max, double fallback)
        => double.IsFinite(value) && value > 0 ? Math.Clamp(value, min, max) : fallback;
}
