using System.Diagnostics;
using OddSnap.Mac.Platform;

namespace OddSnap.Mac.Capture;

/// <summary>
/// Captures with OddSnap's own overlay in the native helper: the screen freezes first, then an
/// area is dragged (it fires the moment the mouse comes up, unless Return must confirm it), or a
/// window is clicked and captured alone with ScreenCaptureKit. Full screen captures the display
/// under the pointer without OddSnap's own windows.
/// </summary>
internal sealed class NativeCaptureEngine : ICaptureEngine
{
    private const string ShutterSound = "/System/Library/Components/CoreAudio.component/Contents/SharedSupport/SystemSounds/system/Screen Capture.aif";

    private readonly INativeHelper _helper;

    public NativeCaptureEngine(INativeHelper helper) => _helper = helper;

    public async Task<CaptureResult> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default)
    {
        var result = await _helper.RunAsync(BuildArguments(request), cancellationToken: cancellationToken).ConfigureAwait(false);
        if (result.String("by") is { } by)
            MacLog.Info("capture", $"{request.Kind} chosen by {by}.");
        var outcome = Interpret(result, request.OutputPath);
        if (outcome.Outcome == CaptureOutcome.Captured && request.PlaySound)
            PlayShutter();
        return outcome;
    }

    /// <summary>The helper arguments for a request. Pure, so it is covered by tests.</summary>
    internal static IReadOnlyList<string> BuildArguments(CaptureRequest request)
    {
        var args = new List<string>();
        switch (request.Kind)
        {
            case CaptureKind.FullScreen:
                args.AddRange(["capture-display", "--out", request.OutputPath]);
                break;
            case CaptureKind.Window:
                args.AddRange(["overlay", "--mode", "window", "--out", request.OutputPath, "--timeout", "300"]);
                if (request.IncludeWindowShadow)
                    args.Add("--shadow");
                break;
            default:
                args.AddRange(["overlay", "--mode", "area", "--out", request.OutputPath, "--timeout", "300"]);
                if (request.ConfirmWithEnter)
                    args.Add("--confirm-with-return");
                if (request.IncludeWindowShadow)
                    args.Add("--shadow");
                break;
        }

        if (request.Script is not null && request.Kind != CaptureKind.FullScreen)
            args.AddRange(["--script", request.Script]);
        return args;
    }

    internal static CaptureResult Interpret(NativeResult result, string outputPath)
    {
        if (result.Cancelled)
            return CaptureResult.Cancelled();
        if (!result.Ok)
            return CaptureResult.Failed(result.Error);
        var path = result.String("path") ?? outputPath;
        return File.Exists(path) && new FileInfo(path).Length > 0
            ? new CaptureResult(CaptureOutcome.Captured, path) { Area = CaptureArea.From(result) }
            : CaptureResult.Failed("The capture was not written.");
    }

    private static void PlayShutter()
    {
        if (!File.Exists(ShutterSound))
            return;
        try
        {
            var startInfo = new ProcessStartInfo("/usr/bin/afplay") { UseShellExecute = false };
            startInfo.ArgumentList.Add(ShutterSound);
            Process.Start(startInfo)?.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }
}
