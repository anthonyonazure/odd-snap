using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using OddSnap.Services;
using Xunit;

namespace OddSnap.Tests;

/// <summary>
/// Structural coverage of capture dispatch, including registered callbacks. These checks do not
/// operate windows or claim to exercise focus, timing, acquisition, or a user's clipboard.
/// The shared persistence and disposable-runner clipboard tests cover downstream behavior.
/// </summary>
public sealed class CaptureRouteWiringTests
{
    [Theory]
    [InlineData("ConfigureTrayIcon", "OnHotkeyPressed")]
    [InlineData("OnOcrHotkeyPressed", "LaunchOverlay")]
    [InlineData("OnPickerHotkeyPressed", "LaunchOverlay")]
    [InlineData("OnHotkeyPressed", "LaunchOverlay")]
    [InlineData("OnToolHotkeyPressed", "LaunchOverlay")]
    [InlineData("OnTrayToolRequested", "OnToolHotkeyPressed")]
    [InlineData("OnTrayToolRequested", "OnFullscreenHotkeyPressed")]
    [InlineData("OnTrayToolRequested", "OnActiveWindowHotkeyPressed")]
    [InlineData("OnTrayToolRequested", "OnScrollCaptureHotkeyPressed")]
    [InlineData("OnCaptureToolbarAction", "OnToolHotkeyPressed")]
    [InlineData("OnCaptureToolbarAction", "OnLastRegionHotkeyPressed")]
    [InlineData("OnFullscreenHotkeyPressed", "CaptureFullscreenNow")]
    [InlineData("OnActiveWindowHotkeyPressed", "CaptureActiveWindowNow")]
    [InlineData("OnLastRegionHotkeyPressed", "CaptureLastRegionNow")]
    [InlineData("OnScrollCaptureHotkeyPressed", "LaunchScrollingCapture")]
    [InlineData("CaptureFullscreenNow", "HandleCaptureResult")]
    [InlineData("CaptureActiveWindowNow", "HandleCaptureResult")]
    [InlineData("CaptureLastRegionNow", "HandleCaptureResult")]
    [InlineData("LaunchScrollingCapture", "HandleCaptureResult")]
    [InlineData("LaunchOverlay", "LaunchOverlayNow")]
    [InlineData("LaunchOverlayNow", "RunOverlayCaptureSession")]
    [InlineData("RunOverlayCaptureSession", "HandleCaptureOrOpenEditor")]
    [InlineData("HandleCaptureOrOpenEditor", "HandleCaptureResult")]
    [InlineData("RunOverlayCaptureSession", "HandleStickerResult")]
    [InlineData("RunOverlayCaptureSession", "HandleUpscaleResult")]
    [InlineData("RunOverlayCaptureSession", "HandleOcrResult")]
    [InlineData("RunOverlayCaptureSession", "TryCopyCaptureTextToClipboard")]
    [InlineData("LaunchToolbarActionFromOverlay", "CaptureFullscreenNow")]
    [InlineData("LaunchToolbarActionFromOverlay", "CaptureActiveWindowNow")]
    [InlineData("LaunchToolbarActionFromOverlay", "LaunchScrollingCapture")]
    [InlineData("OnAiRedirectHotkeyPressed", "LaunchOverlay")]
    [InlineData("OnGifHotkeyPressed", "StartOrStopRecording")]
    [InlineData("StartOrStopRecording", "LaunchGifRecording")]
    [InlineData("LaunchGifRecording", "TryCopyRecordingFileToClipboard")]
    [InlineData("HandleCaptureResult", "PersistCaptureAsync")]
    [InlineData("HandleStickerResult", "PersistCaptureAsync")]
    [InlineData("HandleUpscaleResult", "PersistCaptureAsync")]
    [InlineData("HandleCaptureResult", "TryCopyCaptureOutputToClipboard")]
    [InlineData("HandleStickerResult", "TryCopyCaptureOutputToClipboard")]
    [InlineData("HandleUpscaleResult", "TryCopyCaptureOutputToClipboard")]
    [InlineData("HandleOcrResult", "TryCopyCaptureTextToClipboard")]
    public void RouteRetainsItsSharedResultHandler(string source, string destination)
    {
        var root = typeof(App).GetMethod(source, BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.NotNull(root);
        Assert.Contains(ReferencedMethodsIncludingCallbacks(root, new HashSet<MethodBase>()),
            method => method.DeclaringType == typeof(App) && method.Name == destination);
    }

    [Fact]
    public void OcrUsesHistoryIndependentResultFlow()
    {
        var root = typeof(App).GetMethod("HandleOcrResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Contains(ReferencedMethodsIncludingCallbacks(root, new HashSet<MethodBase>()),
            method => method.DeclaringType == typeof(CaptureTextResultFlow) && method.Name == "Complete");
    }

    [Theory]
    [InlineData(typeof(App), "CaptureActiveWindowNow")]
    [InlineData(typeof(OddSnap.Capture.RegionOverlayForm), "OnMouseUp")]
    public void WindowRoutesUseIndependentAcquisition(Type type, string name)
    {
        var method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        var references = ReferencedMethodsIncludingCallbacks(method, new HashSet<MethodBase>()).ToArray();
        Assert.Contains(references, reference => reference.DeclaringType == typeof(OddSnap.Capture.WindowCapture)
            && reference.Name == "Capture");
        Assert.DoesNotContain(references, reference => reference.DeclaringType == typeof(OddSnap.Capture.ScreenCapture)
            && reference.Name == "CaptureRegion");
    }

    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode))
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(opCode => opCode.Value);

    private static IEnumerable<MethodBase> ReferencedMethodsIncludingCallbacks(MethodBase method, HashSet<MethodBase> visited)
    {
        if (!visited.Add(method))
            yield break;
        if (method.GetCustomAttribute<AsyncStateMachineAttribute>() is { } asyncState)
        {
            var moveNext = asyncState.StateMachineType.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.NonPublic)!;
            foreach (var reference in ReferencedMethodsIncludingCallbacks(moveNext, visited))
                yield return reference;
        }
        var bytes = method.GetMethodBody()?.GetILAsByteArray();
        if (bytes is null)
            yield break;
        for (var offset = 0; offset < bytes.Length;)
        {
            short value = bytes[offset++];
            if (value == 0xfe)
                value = (short)(0xfe00 | bytes[offset++]);
            var opCode = OpCodesByValue[value];
            if (opCode.OperandType == OperandType.InlineMethod)
            {
                var reference = method.Module.ResolveMethod(BitConverter.ToInt32(bytes, offset),
                    method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null)!;
                yield return reference;
                // Follow only compiler-created callbacks, not unrelated application paths.
                if (reference.Module == typeof(App).Module && reference.Name.StartsWith('<'))
                    foreach (var callbackReference in ReferencedMethodsIncludingCallbacks(reference, visited))
                        yield return callbackReference;
            }
            offset += opCode.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(bytes, offset),
                _ => 4
            };
        }
    }
}
