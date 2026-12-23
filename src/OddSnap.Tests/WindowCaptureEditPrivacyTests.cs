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
    public static IEnumerable<object[]> EditCases()
    {
        foreach (var finish in new[] { CaptureMode.Rectangle, CaptureMode.Ocr, CaptureMode.Scan, CaptureMode.Sticker, CaptureMode.Upscale })
        {
            yield return [CaptureMode.CutOut, false, finish, "none"];
            yield return [CaptureMode.CutOut, true, finish, "none"];
            yield return [CaptureMode.Eraser, false, finish, "none"];
            yield return [CaptureMode.Blur, false, finish, "none"];
            foreach (var history in new[] { "undo", "redo", "delete", "multiple cuts", "undo cut" })
                yield return [CaptureMode.CutOut, true, finish, history];
        }
    }

    [Theory]
    [MemberData(nameof(EditCases))]
    public async Task EditSwitchAndClickCannotRestoreLiveContent(CaptureMode edit, bool bakeRedaction,
        CaptureMode finish, string history)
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
                    target.Activate();
                    await Task.Delay(250);
                    var bounds = Dwm.GetExtendedFrameBounds(target.Handle);
                    var screenshot = new Bitmap(400, 300);
                    using (var graphics = Graphics.FromImage(screenshot)) DrawFixture(graphics, false);
                    using var overlay = new RegionOverlayForm(screenshot, bounds, edit);
                    Assert.True(User32.SetWindowPos(target.Handle, User32.HWND_TOPMOST, 0, 0, 0, 0,
                        User32.SWP_NOMOVE | User32.SWP_NOSIZE | User32.SWP_NOACTIVATE));
                    target.Activate();
                    await Task.Delay(100);
                    WindowDetector.SnapshotWindows(bounds);
                    var selected = WindowDetector.GetSnapshotTarget(new Point(200, 200), bounds);
                    Assert.True(selected?.Handle == target.Handle,
                        $"Expected {target.Handle} at {bounds}, selected {selected}; foreground {User32.GetForegroundWindow()}.");
                    var output = new TaskCompletionSource<Bitmap>(TaskCreationOptions.RunContinuationsAsynchronously);
                    overlay.RegionSelected += rect => output.TrySetResult(overlay.RenderCaptureRegion(rect));
                    overlay.OcrRegionSelected += rect => output.TrySetResult(overlay.RenderCaptureRegion(rect));
                    overlay.ScanRegionSelected += rect => output.TrySetResult(overlay.RenderCaptureRegion(rect));
                    overlay.StickerRegionSelected += rect => output.TrySetResult(overlay.RenderCaptureRegion(rect));
                    overlay.UpscaleRegionSelected += rect => output.TrySetResult(overlay.RenderCaptureRegion(rect));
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
                    Assert.Equal(edit == CaptureMode.CutOut ? 1 : 0, CutCount(overlay));
                    if (history == "multiple cuts")
                    {
                        Drag(overlay, new Point(200, 160), new Point(200, 180));
                        Drag(overlay, new Point(200, 190), new Point(200, 200));
                    }
                    else if (history == "undo cut")
                        Key(overlay, Keys.Control | Keys.Z); // Restores the pre-cut redaction.
                    else if (history is "undo" or "redo" or "delete")
                    {
                        Invoke(overlay, "SwitchModeFromHotkey", CaptureMode.Eraser);
                        Drag(overlay, new Point(20, 20), new Point(60, 60));
                        Assert.Single(Annotations(overlay));
                        if (history == "delete")
                        {
                            Invoke(overlay, "SwitchModeFromHotkey", CaptureMode.Select);
                            Mouse(overlay, "OnMouseDown", new Point(40, 40));
                            Mouse(overlay, "OnMouseUp", new Point(40, 40));
                            Key(overlay, Keys.Delete);
                        }
                        else
                        {
                            Key(overlay, Keys.Control | Keys.Z);
                            if (history == "redo") Key(overlay, Keys.Control | Keys.Y);
                        }
                        Assert.Equal(history == "redo" ? 1 : 0, Annotations(overlay).Count);
                    }
                    using var preview = overlay.RenderAnnotatedBitmap();
                    if (history == "multiple cuts")
                    {
                        // Region Cut Out keeps the canvas size and fills freed rows black.
                        Assert.Equal(3, CutCount(overlay));
                        Assert.Equal(Color.Lime.ToArgb(), preview.GetPixel(200, 219).ToArgb());
                        Assert.Equal(Color.Black.ToArgb(), preview.GetPixel(200, 220).ToArgb());
                    }
                    if (history == "undo cut")
                    {
                        Assert.Equal(0, CutCount(overlay));
                        Assert.Single(Annotations(overlay));
                    }
                    Invoke(overlay, "SwitchModeFromHotkey", finish);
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

    private static void Key(RegionOverlayForm overlay, Keys keys) => Invoke(overlay, "OnKeyDown", new KeyEventArgs(keys));

    private static List<Annotation> Annotations(RegionOverlayForm overlay) => (List<Annotation>)typeof(RegionOverlayForm)
        .GetField("_undoStack", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(overlay)!;

    private static int CutCount(RegionOverlayForm overlay) => ((System.Collections.ICollection)typeof(RegionOverlayForm)
        .GetField("_cutOutHistory", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(overlay)!).Count;

    private static void Drag(RegionOverlayForm overlay, Point start, Point end)
    {
        Mouse(overlay, "OnMouseDown", start);
        Mouse(overlay, "OnMouseMove", end);
        Mouse(overlay, "OnMouseUp", end);
    }

    private static void Invoke(RegionOverlayForm overlay, string method, params object[] args) =>
        typeof(RegionOverlayForm).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(overlay, args);
}
