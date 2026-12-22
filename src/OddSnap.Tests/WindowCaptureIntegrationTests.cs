using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using OddSnap.Capture;
using OddSnap.Native;
using Xunit;

namespace OddSnap.Tests;

[CollectionDefinition("Isolated window capture", DisableParallelization = true)]
public sealed class WindowCaptureCollection;

[Collection("Isolated window capture")]
public sealed class WindowCaptureIntegrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeSolidColorWindowIsCaptured(bool black)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("ODDSNAP_IT_WINDOW_CAPTURE") == "1"
            && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
            && Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted",
            "Window creation and capture are restricted to opted-in disposable GitHub-hosted runners.");
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            using var target = new Form
            {
                Text = "OddSnap solid color fixture",
                StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(100, 100, 400, 300),
                TopMost = true,
                FormBorderStyle = FormBorderStyle.None,
                BackColor = black ? Color.Black : Color.White
            };
            target.Shown += async (_, _) =>
            {
                try
                {
                    target.Update();
                    await Task.Delay(250);
                    var identity = WindowCaptureTarget.FromWindow(target.Handle);
                    var notices = new List<string>();
                    using var image = await Task.Run(() => WindowCapture.Capture(identity, notice: notices.Add));
                    Assert.Equal(identity.Bounds.Size, image.Size);
                    for (int y = 0; y < image.Height; y++)
                        for (int x = 0; x < image.Width; x++)
                            Assert.Equal(target.BackColor.ToArgb(), image.GetPixel(x, y).ToArgb());
                    if (black) Assert.Equal(WindowCapture.BlackFrameNotice, Assert.Single(notices));
                    else Assert.Empty(notices);
                    finished.TrySetResult();
                }
                catch (Exception ex) { finished.TrySetException(ex); }
                finally { target.Close(); }
            };
            Application.Run(target);
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
    }

    [Theory]
    [InlineData(false, false, 100)]
    [InlineData(true, false, 100)]
    [InlineData(false, true, 100)]
    [InlineData(true, true, 100)]
    [InlineData(false, false, -80)]
    [InlineData(true, false, -80)]
    public async Task CoveredWindowContainsItsOwnPixelsWithoutChangingForeground(bool softwareOnly, bool decorated, int left)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("ODDSNAP_IT_WINDOW_CAPTURE") == "1"
            && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
            && Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted",
            "Window creation and capture are restricted to opted-in disposable GitHub-hosted runners.");
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            using var back = new Form
            {
                Text = "OddSnap generated capture fixture",
                StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(100, 100, 400, 300),
                TopMost = true,
                FormBorderStyle = decorated ? FormBorderStyle.Sizable : FormBorderStyle.None,
                BackColor = Color.Lime
            };
            using var front = new Form
            {
                Text = "OddSnap generated occluder",
                StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(250, 160, 200, 180),
                TopMost = true,
                FormBorderStyle = FormBorderStyle.None,
                BackColor = Color.Red
            };
            back.Paint += (_, e) => e.Graphics.FillRectangle(Brushes.Blue, 20, 20, 60, 60);
            back.Shown += async (_, _) =>
            {
                try
                {
                    // Paint the fixture before moving it partly off screen. WGC can recover
                    // rendered backing pixels, not pixels a GDI app never painted at all.
                    back.Update();
                    await Task.Delay(100);
                    back.Left = left;
                    front.Location = back.PointToScreen(new Point(150, 60));
                    front.Show(back);
                    front.Activate();
                    await Task.Delay(250);
                    var foreground = User32.GetForegroundWindow();
                    Assert.Equal(front.Handle, foreground);
                    var handle = back.Handle;
                    var bounds = Dwm.GetExtendedFrameBounds(handle);
                    // On the baseline this calls its screen-crop implementation. On the fix,
                    // reflection invokes the new backend, so the same pixel assertion proves both.
                    using var image = await Task.Run(() => CaptureWindowOrBaseline(handle, bounds, softwareOnly));
                    Assert.Equal(bounds.Size, image.Size);
                    var green = back.PointToScreen(new Point(200, 120)) - new Size(bounds.Location);
                    var blue = back.PointToScreen(new Point(40, 40)) - new Size(bounds.Location);
                    Assert.Equal(Color.Lime.ToArgb(), image.GetPixel(green.X, green.Y).ToArgb());
                    Assert.Equal(Color.Blue.ToArgb(), image.GetPixel(blue.X, blue.Y).ToArgb());
                    Assert.Equal(foreground, User32.GetForegroundWindow());
                    Assert.True(User32.IsWindowVisible(front.Handle));
                    var virtualBounds = ScreenCapture.GetVirtualScreenBounds();
                    WindowDetector.SnapshotWindows(virtualBounds);
                    var overlap = back.PointToScreen(new Point(200, 120)) - new Size(virtualBounds.Location);
                    var exposed = back.PointToScreen(new Point(100, 30)) - new Size(virtualBounds.Location);
                    Assert.Equal(front.Handle, WindowDetector.GetSnapshotTarget(overlap, virtualBounds)?.Handle);
                    var frontBounds = Dwm.GetExtendedFrameBounds(front.Handle);
                    frontBounds.Offset(-virtualBounds.X, -virtualBounds.Y);
                    Assert.Equal(frontBounds, WindowDetector.GetFastDetectionRectAtPoint(
                        overlap, virtualBounds, OddSnap.Models.WindowDetectionMode.WindowOnly));
                    var exposedTarget = WindowDetector.GetSnapshotTarget(exposed, virtualBounds)?.Handle ?? 0;
                    Assert.True(back.Handle == exposedTarget,
                        $"Expected fixture {Describe(back.Handle)}, detected {Describe(exposedTarget)} at {exposed}.");
                    var target = WindowCaptureTarget.FromWindow(handle);
                    Assert.True(User32.SetWindowDisplayAffinity(handle, 0x11));
                    WindowDetector.SnapshotWindows(virtualBounds);
                    Assert.Null(WindowDetector.GetSnapshotTarget(exposed, virtualBounds));
                    Assert.Throws<InvalidOperationException>(() => WindowCapture.Capture(target));
                    Assert.True(User32.SetWindowDisplayAffinity(handle, 0));
                    back.Close();
                    Assert.Throws<InvalidOperationException>(() => WindowCapture.Capture(target));
                    finished.TrySetResult();
                }
                catch (Exception ex) { finished.TrySetException(ex); }
                finally { WindowDetector.ClearSnapshot(); front.Close(); back.Close(); }
            };
            Application.Run(back);
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    private static string Describe(nint handle)
    {
        var title = new char[256];
        var name = new char[256];
        int titleLength = User32.GetWindowTextW(handle, title, title.Length);
        int nameLength = User32.GetClassNameW(handle, name, name.Length);
        return $"{handle} ({new string(title, 0, titleLength)}, {new string(name, 0, nameLength)}, {Dwm.GetExtendedFrameBounds(handle)})";
    }

    private static Bitmap CaptureWindowOrBaseline(nint handle, Rectangle bounds, bool softwareOnly)
    {
        var assembly = typeof(ScreenCapture).Assembly;
        var capture = assembly.GetType("OddSnap.Capture.WindowCapture");
        if (capture is null) return ScreenCapture.CaptureRegion(bounds);
        var targetType = assembly.GetType("OddSnap.Capture.WindowCaptureTarget")!;
        var target = targetType.GetMethod("FromWindow", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [handle]);
        return (Bitmap)capture.GetMethod("Capture", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [target, false, softwareOnly, null])!;
    }
}
