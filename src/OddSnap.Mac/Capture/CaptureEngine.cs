namespace OddSnap.Mac.Capture;

public enum CaptureKind
{
    Area,
    Window,
    FullScreen
}

public enum CaptureOutcome
{
    Captured,
    Cancelled,
    Failed
}

/// <param name="ConfirmWithEnter">For an area: the box waits for Return (or a click on it) instead
/// of capturing the moment the mouse comes up. Off unless the person turned it on.</param>
public sealed record CaptureRequest(CaptureKind Kind, string OutputPath, bool PlaySound, bool IncludeWindowShadow, bool ConfirmWithEnter = false)
{
    /// <summary>A scripted overlay selection, for automated checks.</summary>
    public string? Script { get; init; }
}

public sealed record CaptureResult(CaptureOutcome Outcome, string? FilePath = null, string? Error = null)
{
    /// <summary>Where the capture was on screen, when the engine knows (an area or a window).</summary>
    public CaptureArea? Area { get; init; }

    public static CaptureResult Cancelled() => new(CaptureOutcome.Cancelled);

    public static CaptureResult Failed(string error) => new(CaptureOutcome.Failed, Error: error);
}

/// <summary>A place on screen in global points, measured from the top left of the main display.</summary>
public readonly record struct CaptureArea(double X, double Y, double Width, double Height)
{
    public double MidX => X + (Width / 2);

    public double Bottom => Y + Height;

    /// <summary>The overlay's --script selection for this same place.</summary>
    public string RectScript => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"rect:{X:0.###},{Y:0.###},{Width:0.###},{Height:0.###}");

    /// <summary>The overlay's --script pick of the window at this place's centre.</summary>
    public string WindowScript => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"window:{MidX:0.###},{Y + (Height / 2):0.###}");

    /// <summary>The place a helper result reports (x, y, width, height), or null when it has none.</summary>
    internal static CaptureArea? From(OddSnap.Mac.Platform.NativeResult result)
    {
        var (x, y, width, height) = (result.Number("x"), result.Number("y"), result.Number("width"), result.Number("height"));
        return x is null || y is null || width is not > 0 || height is not > 0
            ? null
            : new CaptureArea(x.Value, y.Value, width.Value, height.Value);
    }
}

/// <summary>
/// Takes one screenshot and writes it as a PNG. The rest of the app only sees this interface, so
/// the engine can move from the built-in screencapture tool to a ScreenCaptureKit helper without
/// touching the capture pipeline.
/// </summary>
public interface ICaptureEngine
{
    Task<CaptureResult> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default);
}
