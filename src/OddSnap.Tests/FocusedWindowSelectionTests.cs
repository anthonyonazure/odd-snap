using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using OddSnap.Capture;
using OddSnap.Models;
using OddSnap.Native;
using Xunit;

namespace OddSnap.Tests;

[Collection("Isolated window capture")]
public sealed class FocusedWindowSelectionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FocusedOnlyFiltersHoverAndClickButNotDragging(bool allowOtherWindows)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("ODDSNAP_IT_WINDOW_CAPTURE") == "1"
            && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
            && Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted",
            "Native fixtures run only on opted-in disposable Windows runners.");
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            using var focused = new Form
            {
                Text = "Focused fixture",
                Bounds = new Rectangle(100, 100, 220, 220),
                StartPosition = FormStartPosition.Manual,
                TopMost = true,
                BackColor = Color.Lime
            };
            using var other = new Form
            {
                Text = "Other fixture",
                Bounds = new Rectangle(400, 100, 220, 220),
                StartPosition = FormStartPosition.Manual,
                TopMost = true,
                BackColor = Color.Blue
            };
            focused.Shown += async (_, _) =>
            {
                try
                {
                    other.Show();
                    focused.Activate();
                    await Task.Delay(150);
                    var originalForeground = User32.GetForegroundWindow();
                    Assert.Equal(focused.Handle, originalForeground);
                    var bounds = new Rectangle(0, 0, 800, 600);
                    using var bitmap = new Bitmap(800, 600);
                    using var overlay = new RegionOverlayForm((Bitmap)bitmap.Clone(), bounds, CaptureMode.Rectangle)
                    {
                        AllowedWindow = allowOtherWindows ? null : originalForeground,
                        ShowCaptureMagnifier = false
                    };
                    // No snapshot yet: focused-only must not fall back to a live search.
                    WindowDetector.ClearSnapshot();
                    if (!allowOtherWindows)
                        Assert.Equal(Rectangle.Empty, Invoke(overlay, "ResolveClickAutoDetectRect", new Point(500, 200)));
                    WindowDetector.SnapshotWindows(bounds, overlay.AllowedWindow);
                    if (!allowOtherWindows)
                    {
                        // A late snapshot from another capture must not bypass this overlay's restriction.
                        WindowDetector.SnapshotWindows(bounds);
                        Assert.Equal(Rectangle.Empty, Invoke(overlay, "ResolveClickAutoDetectRect", new Point(500, 200)));
                        WindowDetector.SnapshotWindows(bounds, overlay.AllowedWindow);
                    }
                    Assert.Equal(focused.Handle, WindowDetector.GetSnapshotTarget(new Point(200, 200), bounds)?.Handle);
                    Assert.True(WindowDetector.TryGetSnapshotDetectionRectAtPoint(new Point(500, 200), bounds,
                        WindowDetectionMode.WindowOnly, out var otherRect));
                    Assert.Equal(!allowOtherWindows, otherRect.IsEmpty);
                    if (allowOtherWindows)
                        Assert.Equal(other.Handle, WindowDetector.GetSnapshotTarget(new Point(500, 200), bounds)?.Handle);
                    else
                        Assert.Null(WindowDetector.GetSnapshotTarget(new Point(500, 200), bounds));

                    var captures = new List<Rectangle>();
                    overlay.RegionSelected += captures.Add;
                    if (!allowOtherWindows)
                    {
                        Mouse(overlay, "OnMouseDown", new Point(500, 200));
                        Mouse(overlay, "OnMouseUp", new Point(500, 200));
                        Assert.Empty(captures); // Not even a fullscreen fallback.
                    }
                    Mouse(overlay, "OnMouseDown", new Point(450, 180));
                    Mouse(overlay, "OnMouseMove", new Point(550, 260));
                    Mouse(overlay, "OnMouseUp", new Point(550, 260));
                    Assert.Equal(new Rectangle(450, 180, 100, 80), Assert.Single(captures));

                    using var clickOverlay = new RegionOverlayForm((Bitmap)bitmap.Clone(), bounds, CaptureMode.Rectangle)
                    { AllowedWindow = overlay.AllowedWindow, ShowCaptureMagnifier = false };
                    var selected = new TaskCompletionSource<Rectangle>(TaskCreationOptions.RunContinuationsAsynchronously);
                    clickOverlay.RegionSelected += rect => selected.TrySetResult(rect);
                    clickOverlay.WindowCaptureFailed += message => selected.TrySetException(new Exception(message));
                    var click = allowOtherWindows ? new Point(500, 200) : new Point(200, 200);
                    Mouse(clickOverlay, "OnMouseDown", click);
                    Mouse(clickOverlay, "OnMouseUp", click);
                    var capturedRect = await selected.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.Equal(Dwm.GetExtendedFrameBounds(allowOtherWindows ? other.Handle : focused.Handle), capturedRect);

                    // Focus changes after the capture began do not change the frozen choice.
                    other.Activate();
                    WindowDetector.SnapshotWindows(bounds, overlay.AllowedWindow);
                    if (!allowOtherWindows)
                    {
                        Assert.Null(WindowDetector.GetSnapshotTarget(new Point(500, 200), bounds));
                        focused.Close();
                        WindowDetector.SnapshotWindows(bounds, overlay.AllowedWindow);
                        Assert.Null(WindowDetector.GetSnapshotTarget(new Point(200, 200), bounds));
                    }
                    finished.TrySetResult();
                }
                catch (Exception ex) { finished.TrySetException(ex); }
                finally { WindowDetector.ClearSnapshot(); other.Close(); focused.Close(); }
            };
            Application.Run(focused);
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
    }

    private static object? Invoke(RegionOverlayForm overlay, string method, params object[] args) =>
        typeof(RegionOverlayForm).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(overlay, args);

    private static void Mouse(RegionOverlayForm overlay, string method, Point point) =>
        Invoke(overlay, method, new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0));
}
