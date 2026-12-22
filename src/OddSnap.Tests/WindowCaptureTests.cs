using System.Drawing;
using OddSnap.Capture;
using Xunit;

namespace OddSnap.Tests;

public sealed class WindowCaptureTests
{
    [Theory]
    [InlineData("#32768")]
    [InlineData("tooltips_class32")]
    [InlineData("Shell_TrayWnd")]
    public void PopupsBlockSelectionOfWindowsBehindThem(string className)
    {
        Assert.False(WindowDetector.IsPassThroughWindowCandidate(0, className));
        Assert.False(WindowDetector.IsSnappableWindowCandidate(0, 0, className, "popup"));
    }

    [Fact]
    public void WindowFrameIsNotClippedToDisplayBounds()
    {
        Assert.Equal(new Rectangle(0, 0, 1600, 1200),
            WindowCapture.GetFrameCrop(new Size(1600, 1200), new Size(1600, 1200)));
        Assert.Throws<InvalidOperationException>(() =>
            WindowCapture.GetFrameCrop(new Size(800, 600), new Size(1600, 1200)));
    }

    [Fact]
    public void BlankHardwareFrameRetriesSoftwareWithoutReturningIt()
    {
        var calls = new List<bool>();
        using var result = WindowCapture.CaptureUsingBackends(software =>
        {
            calls.Add(software);
            return software ? Pattern() : new Bitmap(4, 4);
        });
        Assert.Equal(new[] { false, true }, calls);
        Assert.Equal(Color.Blue.ToArgb(), result.GetPixel(0, 0).ToArgb());
    }

    [Fact]
    public void BothBackendsFailWithExplicitAreaCaptureAdvice()
    {
        var calls = new List<bool>();
        var error = Assert.Throws<InvalidOperationException>(() => WindowCapture.CaptureUsingBackends(software =>
        {
            calls.Add(software);
            throw new InvalidOperationException("unavailable");
        }));
        Assert.Equal(new[] { false, true }, calls);
        Assert.Contains("drag an area", error.Message);
    }

    [Fact]
    public void BlackTransparentAndUniformWhiteFramesAreRejected()
    {
        using var bitmap = new Bitmap(4, 4);
        Assert.False(WindowCapture.HasVisibleContent(bitmap));
        using var graphics = Graphics.FromImage(bitmap);
        foreach (var color in new[] { Color.Black, Color.White, Color.Red })
        {
            graphics.Clear(color);
            Assert.False(WindowCapture.HasVisibleContent(bitmap));
        }
    }

    [Fact]
    public void ClosedWindowProducesNoImage()
    {
        Assert.Throws<InvalidOperationException>(() => WindowCapture.Capture(default));
    }

    private static Bitmap Pattern()
    {
        var bitmap = new Bitmap(4, 4);
        using (var graphics = Graphics.FromImage(bitmap)) graphics.Clear(Color.Lime);
        bitmap.SetPixel(0, 0, Color.Blue);
        return bitmap;
    }
}
