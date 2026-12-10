using OddSnap.Models;

namespace OddSnap.Helpers;

/// <summary>What a floating toolbar button does when pressed.</summary>
public enum FloatingToolbarActionKind
{
    /// <summary>Opens the capture overlay in <see cref="FloatingToolbarAction.Mode"/>.</summary>
    Overlay,
    Fullscreen,
    ActiveWindow,
    ScrollCapture,
    LastRegion,
    /// <summary>Records in the format chosen in Settings.</summary>
    Record,
    /// <summary>Records a GIF whatever the Settings format is.</summary>
    RecordGif,
    AiRedirect,
    /// <summary>Cycles the capture delay (off, 3, 5, 10 seconds) instead of capturing.</summary>
    Delay,
    History,
    RecentCaptures,
    Settings
}

/// <param name="Label">English source text for menus, tooltips and the Customize list.</param>
/// <param name="ShortLabel">English source text shown under the icon on a panel tile.</param>
/// <param name="IconId">Icon id for <see cref="FluentIcons"/>.</param>
public sealed record FloatingToolbarAction(
    string Id,
    string Label,
    string ShortLabel,
    string IconId,
    FloatingToolbarActionKind Kind,
    CaptureMode? Mode = null)
{
    public bool IsRecording => Kind is FloatingToolbarActionKind.Record or FloatingToolbarActionKind.RecordGif;
}

/// <summary>Every button the floating capture toolbar can carry.</summary>
public static class FloatingToolbarActions
{
    /// <summary>Shown in place of the buttons when the toolbar has none, so it can still be filled.</summary>
    public const string AddButtonsId = "_addButtons";

    public static readonly IReadOnlyList<FloatingToolbarAction> All =
    [
        new("rect", "Rectangle Select", "Area", "rect", FloatingToolbarActionKind.Overlay, CaptureMode.Rectangle),
        new("_activeWindow", "Active window", "Window", "activeWindow", FloatingToolbarActionKind.ActiveWindow),
        new("_fullscreen", "Fullscreen capture", "Full screen", "fullscreen", FloatingToolbarActionKind.Fullscreen),
        new("_scrollCapture", "Scroll capture", "Scrolling", "scrollCapture", FloatingToolbarActionKind.ScrollCapture),
        new("_record", "Record", "Record", "record", FloatingToolbarActionKind.Record),
        new("_recordGif", "Record GIF", "GIF", "gif", FloatingToolbarActionKind.RecordGif),
        new("_delay", "Capture delay", "Delay", "timer", FloatingToolbarActionKind.Delay),
        new("ocr", "OCR", "OCR", "ocr", FloatingToolbarActionKind.Overlay, CaptureMode.Ocr),
        new("picker", "Color Picker", "Color", "picker", FloatingToolbarActionKind.Overlay, CaptureMode.ColorPicker),
        new("scan", "QR/Barcode", "QR/Barcode", "scan", FloatingToolbarActionKind.Overlay, CaptureMode.Scan),
        new("ruler", "Ruler", "Ruler", "ruler", FloatingToolbarActionKind.Overlay, CaptureMode.Ruler),
        new("center", "Center Select", "Center", "center", FloatingToolbarActionKind.Overlay, CaptureMode.Center),
        new("free", "Freeform Select", "Freeform", "free", FloatingToolbarActionKind.Overlay, CaptureMode.Freeform),
        new("_lastRegion", "Last captured region", "Last region", "rect", FloatingToolbarActionKind.LastRegion),
        new("sticker", "Sticker", "Sticker", "sticker", FloatingToolbarActionKind.Overlay, CaptureMode.Sticker),
        new("upscale", "Upscale", "Upscale", "upscale", FloatingToolbarActionKind.Overlay, CaptureMode.Upscale),
        new("_aiRedirect", "AI Redirects", "AI Redirects", "ai_redirect", FloatingToolbarActionKind.AiRedirect),
        new("_history", "History", "History", "history", FloatingToolbarActionKind.History),
        new("_recentCaptures", "Recent captures", "Recent captures", "folder", FloatingToolbarActionKind.RecentCaptures),
        new("_settings", "Settings", "Settings", "gear", FloatingToolbarActionKind.Settings),
    ];

    private static readonly Dictionary<string, FloatingToolbarAction> ById =
        All.ToDictionary(action => action.Id, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> DefaultIds { get; } =
        ["rect", "_activeWindow", "_fullscreen", "_scrollCapture", "_record", "_delay", "ocr", "picker"];

    public static FloatingToolbarAction? Find(string? id)
        => id is not null && ById.TryGetValue(id, out var action) ? action : null;

    /// <summary>Drops unknown and repeated ids and fixes their spelling. Null stays null (the default set).</summary>
    public static List<string>? NormalizeIds(IEnumerable<string>? ids)
    {
        if (ids is null)
            return null;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var id in ids)
        {
            if (Find(id) is { } action && seen.Add(action.Id))
                result.Add(action.Id);
        }

        return result;
    }

    /// <summary>The buttons to show, in order.</summary>
    public static IReadOnlyList<FloatingToolbarAction> Resolve(IEnumerable<string>? ids)
        => (NormalizeIds(ids) ?? DefaultIds.ToList()).Select(id => ById[id]).ToList();

    /// <summary>Delay steps the Delay button cycles through, matching Settings.</summary>
    public static int NextDelay(int currentSeconds) => currentSeconds switch
    {
        0 => 3,
        3 => 5,
        5 => 10,
        _ => 0
    };
}
