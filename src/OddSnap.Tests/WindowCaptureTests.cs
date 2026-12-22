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

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(255, 255, 255)]
    [InlineData(255, 0, 0)]
    public void SuccessfulOpaqueSolidColorFrameIsReturned(int red, int green, int blue)
    {
        int attempts = 0;
        var notices = new List<string>();
        using var result = WindowCapture.CaptureUsingBackends(_ =>
        {
            attempts++;
            var bitmap = new Bitmap(4, 4);
            using (var graphics = Graphics.FromImage(bitmap)) graphics.Clear(Color.FromArgb(red, green, blue));
            return bitmap;
        }, notice: notices.Add);
        bool black = red == 0 && green == 0 && blue == 0;
        Assert.Equal(black ? 2 : 1, attempts);
        if (black) Assert.Equal(WindowCapture.BlackFrameNotice, Assert.Single(notices));
        else Assert.Empty(notices);
        Assert.Equal(Color.FromArgb(red, green, blue).ToArgb(), result.GetPixel(0, 0).ToArgb());
    }

    [Fact]
    public void BlackHardwareFrameRetriesSoftwareAndReturnsRealContentWithoutNotice()
    {
        var attempts = new List<bool>();
        var notices = new List<string>();
        using var result = WindowCapture.CaptureUsingBackends(software =>
        {
            attempts.Add(software);
            if (software) return Pattern();
            var bitmap = new Bitmap(4, 4);
            using (var graphics = Graphics.FromImage(bitmap)) graphics.Clear(Color.Black);
            return bitmap;
        }, notice: notices.Add);
        Assert.Equal(new[] { false, true }, attempts);
        Assert.Equal(Color.Blue.ToArgb(), result.GetPixel(0, 0).ToArgb());
        Assert.Empty(notices);
    }

    [Fact]
    public void InvisibleRgbDoesNotMakeBlackContentLookNonBlack()
    {
        using var bitmap = new Bitmap(4, 4);
        bitmap.SetPixel(0, 0, Color.FromArgb(0, 255, 255, 255));
        Assert.False(WindowCapture.IsCompletelyBlack(bitmap));
        bitmap.SetPixel(1, 1, Color.Black);
        Assert.True(WindowCapture.IsCompletelyBlack(bitmap));
    }

    [Fact]
    public void BlackNoticeSurvivesTheNormalSaveToastWithoutAnExtraSound()
    {
        var notice = OddSnap.UI.ToastSpec.WindowCaptureNotice(WindowCapture.BlackFrameNotice);
        Assert.Equal(WindowCapture.BlackFrameNotice, notice.Body);
        Assert.True(notice.AutoPin);
        Assert.True(notice.SuppressSound);
        Assert.False(OddSnap.Helpers.ToastPinPolicy.CanReplaceCurrent(notice.AutoPin));
    }

    [Fact]
    public void FullyTransparentFrameIsRejected()
    {
        using var bitmap = new Bitmap(4, 4);
        Assert.False(WindowCapture.HasVisibleContent(bitmap));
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
