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
    public async Task CoveredWindowContainsItsOwnPixelsWithoutChangingForeground(bool softwareOnly)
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
                FormBorderStyle = FormBorderStyle.None,
                BackColor = Color.Lime
            };
            using var front = new Form
            {
                Text = "OddSnap generated occluder",
                StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(250, 160, 200, 180),
                FormBorderStyle = FormBorderStyle.None,
                BackColor = Color.Red
            };
            back.Paint += (_, e) => e.Graphics.FillRectangle(Brushes.Blue, 20, 20, 60, 60);
            back.Shown += async (_, _) =>
            {
                try
                {
                    front.Show();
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
                    Assert.Equal(Color.Lime.ToArgb(), image.GetPixel(200, 120).ToArgb());
                    Assert.Equal(Color.Blue.ToArgb(), image.GetPixel(40, 40).ToArgb());
                    Assert.Equal(foreground, User32.GetForegroundWindow());
                    Assert.True(User32.IsWindowVisible(front.Handle));
                    finished.TrySetResult();
                }
                catch (Exception ex) { finished.TrySetException(ex); }
                finally { front.Close(); back.Close(); }
            };
            Application.Run(back);
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    private static Bitmap CaptureWindowOrBaseline(nint handle, Rectangle bounds, bool softwareOnly)
    {
        var assembly = typeof(ScreenCapture).Assembly;
        var capture = assembly.GetType("OddSnap.Capture.WindowCapture");
        if (capture is null) return ScreenCapture.CaptureRegion(bounds);
        var targetType = assembly.GetType("OddSnap.Capture.WindowCaptureTarget")!;
        var target = targetType.GetMethod("FromWindow", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [handle]);
        return (Bitmap)capture.GetMethod("Capture", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [target, false, softwareOnly])!;
    }
}
