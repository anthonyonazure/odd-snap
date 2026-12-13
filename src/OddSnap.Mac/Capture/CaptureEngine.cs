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
    public static CaptureResult Cancelled() => new(CaptureOutcome.Cancelled);

    public static CaptureResult Failed(string error) => new(CaptureOutcome.Failed, Error: error);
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
