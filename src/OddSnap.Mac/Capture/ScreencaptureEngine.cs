using System.Diagnostics;
using OddSnap.Mac.Platform;

namespace OddSnap.Mac.Capture;

/// <summary>
/// Captures through macOS's own /usr/sbin/screencapture tool, which uses ScreenCaptureKit
/// underneath. Area and window captures use its interactive selection (Esc cancels; Space
/// switches between area and window), and full screen captures the display under the pointer.
/// Because OddSnap starts the tool, macOS asks for, and checks, OddSnap's Screen Recording grant.
/// </summary>
internal sealed class ScreencaptureEngine : ICaptureEngine
{
    public const string ToolPath = "/usr/sbin/screencapture";

    private readonly IDisplayLocator _displays;

    public ScreencaptureEngine(IDisplayLocator displays) => _displays = displays;

    public async Task<CaptureResult> CaptureAsync(CaptureRequest request, CancellationToken cancellationToken = default)
    {
        var displayNumber = request.Kind == CaptureKind.FullScreen ? _displays.DisplayNumberUnderPointer() : null;
        var arguments = BuildArguments(request, displayNumber);

        var startInfo = new ProcessStartInfo(ToolPath)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        try
        {
            if (File.Exists(request.OutputPath))
                File.Delete(request.OutputPath);

            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("screencapture did not start.");
            using var registration = cancellationToken.Register(() =>
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill();
                }
                catch (InvalidOperationException)
                {
                }
            });
            var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            var stderr = (await stderrTask.ConfigureAwait(false)).Trim();

            return Interpret(request, process.ExitCode, stderr, cancellationToken.IsCancellationRequested);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return CaptureResult.Failed(ex.Message);
        }
    }

    /// <summary>The screencapture arguments for a request. Pure, so it is covered by tests.</summary>
    internal static IReadOnlyList<string> BuildArguments(CaptureRequest request, int? displayNumber)
    {
        var args = new List<string>();
        switch (request.Kind)
        {
            case CaptureKind.Area:
                args.Add("-i"); // interactive
                args.Add("-s"); // start in selection mode
                break;
            case CaptureKind.Window:
                args.Add("-i");
                args.Add("-w"); // start in window mode
                if (!request.IncludeWindowShadow)
                    args.Add("-o");
                break;
            case CaptureKind.FullScreen:
                if (displayNumber is > 0)
                {
                    args.Add("-D");
                    args.Add(displayNumber.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                else
                {
                    args.Add("-m"); // main display
                }

                break;
        }

        if (!request.PlaySound)
            args.Add("-x");
        args.Add("-t");
        args.Add("png");
        args.Add(request.OutputPath);
        return args;
    }

    /// <summary>
    /// Turns the tool's result into an outcome. A cancelled interactive capture leaves no file,
    /// whatever the exit code says, so the file is what decides.
    /// </summary>
    internal static CaptureResult Interpret(CaptureRequest request, int exitCode, string stderr, bool cancelled)
    {
        var info = new FileInfo(request.OutputPath);
        if (info.Exists && info.Length > 0)
            return new CaptureResult(CaptureOutcome.Captured, request.OutputPath);

        if (cancelled || request.Kind != CaptureKind.FullScreen)
            return CaptureResult.Cancelled();

        var detail = string.IsNullOrWhiteSpace(stderr) ? $"screencapture exited with code {exitCode}." : stderr;
        return CaptureResult.Failed(detail);
    }
}
