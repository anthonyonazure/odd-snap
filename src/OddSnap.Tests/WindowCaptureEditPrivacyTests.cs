using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using OddSnap.Capture;
using OddSnap.Models;
using OddSnap.Native;
using Xunit;

namespace OddSnap.Tests;

[Collection("Isolated window capture")]
public sealed class WindowCaptureEditPrivacyTests
{
    [Theory]
    [InlineData(CaptureMode.CutOut, false)]
    [InlineData(CaptureMode.CutOut, true)]
    [InlineData(CaptureMode.Eraser, false)]
    [InlineData(CaptureMode.Blur, false)]
    public async Task EditSwitchToRectangleAndClickCannotRestoreLiveContent(CaptureMode edit, bool bakeRedaction)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("ODDSNAP_IT_WINDOW_CAPTURE") == "1"
            && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
            && Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted",
            "Native fixtures run only on opted-in disposable GitHub-hosted runners.");
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            bool changed = false;
            using var target = new Form
            {
                Text = "OddSnap edit privacy fixture",
                TopMost = true,
                StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(100, 100, 400, 300),
                FormBorderStyle = FormBorderStyle.None
            };
            target.Paint += (_, e) => DrawFixture(e.Graphics, changed);
            target.Shown += async (_, _) =>
            {
                try
                {
                    target.Update();
                    await Task.Delay(100);
                    var bounds = Dwm.GetExtendedFrameBounds(target.Handle);
                    var screenshot = new Bitmap(400, 300);
                    using (var graphics = Graphics.FromImage(screenshot)) DrawFixture(graphics, false);
                    using var overlay = new RegionOverlayForm(screenshot, bounds, edit);
                    Assert.True(User32.SetWindowPos(target.Handle, User32.HWND_TOPMOST, 0, 0, 0, 0,
                        User32.SWP_NOMOVE | User32.SWP_NOSIZE | User32.SWP_NOACTIVATE));
                    WindowDetector.SnapshotWindows(bounds);
                    Assert.Equal(target.Handle, WindowDetector.GetSnapshotTarget(new Point(200, 200), bounds)?.Handle);
                    var output = new TaskCompletionSource<Bitmap>(TaskCreationOptions.RunContinuationsAsynchronously);
                    overlay.RegionSelected += rect => output.TrySetResult(overlay.RenderCaptureRegion(rect));
                    overlay.WindowCaptureFailed += error => output.TrySetException(new Exception(error));
                    if (bakeRedaction)
                    {
                        Invoke(overlay, "SwitchModeFromHotkey", CaptureMode.Eraser);
                        Mouse(overlay, "OnMouseDown", new Point(240, 10));
                        Mouse(overlay, "OnMouseMove", new Point(310, 80));
                        Mouse(overlay, "OnMouseUp", new Point(310, 80));
                        Invoke(overlay, "SwitchModeFromHotkey", CaptureMode.CutOut);
                    }
                    // Exercise the actual mouse handlers and tool switch, not just the renderer.
                    var start = edit == CaptureMode.CutOut ? new Point(200, 100) : new Point(240, 10);
                    var end = edit == CaptureMode.CutOut ? new Point(200, 150) : new Point(310, 80);
                    Mouse(overlay, "OnMouseDown", start);
                    Mouse(overlay, "OnMouseMove", end);
                    Mouse(overlay, "OnMouseUp", end);
                    using var preview = overlay.RenderAnnotatedBitmap();
                    Invoke(overlay, "SwitchModeFromHotkey", CaptureMode.Rectangle);
                    // The underlying app changes while the frozen edited preview stays still.
                    changed = true;
                    target.Invalidate();
                    target.Update();
                    Mouse(overlay, "OnMouseMove", new Point(200, 200));
                    Mouse(overlay, "OnMouseDown", new Point(200, 200));
                    Mouse(overlay, "OnMouseUp", new Point(200, 200));
                    using var result = await output.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.Equal(preview.Size, result.Size);
                    for (int y = 0; y < preview.Height; y++)
                        for (int x = 0; x < preview.Width; x++)
                            Assert.Equal(preview.GetPixel(x, y).ToArgb(), result.GetPixel(x, y).ToArgb());
                    finished.TrySetResult();
                }
                catch (Exception ex) { finished.TrySetException(ex); }
                finally { WindowDetector.ClearSnapshot(); target.Close(); }
            };
            Application.Run(target);
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)), "Fixture window must close before the next test.");
    }

    private static void DrawFixture(Graphics graphics, bool changed)
    {
        graphics.Clear(changed ? Color.Blue : Color.Lime);
        graphics.FillRectangle(Brushes.Red, 0, 100, 400, 50);
        graphics.FillRectangle(Brushes.Red, 250, 20, 50, 50);
        if (changed) graphics.FillRectangle(Brushes.Red, 330, 200, 30, 30);
    }

    private static void Mouse(RegionOverlayForm overlay, string method, Point point) =>
        Invoke(overlay, method, new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0));

    private static void Invoke(RegionOverlayForm overlay, string method, params object[] args) =>
        typeof(RegionOverlayForm).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(overlay, args);
}
