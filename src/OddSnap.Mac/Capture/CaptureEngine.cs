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

public sealed record CaptureRequest(CaptureKind Kind, string OutputPath, bool PlaySound, bool IncludeWindowShadow);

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
