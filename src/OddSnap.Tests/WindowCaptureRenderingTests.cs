using System.Drawing;
using System.Reflection;
using OddSnap.Capture;
using OddSnap.Models;
using Xunit;

namespace OddSnap.Tests;

[Collection("Isolated window capture")]
public sealed class WindowCaptureRenderingTests
{
    [Theory]
    [InlineData(100)]
    [InlineData(-80)]
    public async Task EditedPreviewCannotBeReplacedEvenByAnAlreadyAcquiredWindow(int left)
    {
        // Generated bitmaps only. The form is never shown and no screen/clipboard is read.
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var frozen = new Bitmap(800, 600);
                using (var graphics = Graphics.FromImage(frozen)) graphics.Clear(Color.Red);
                using var overlay = new RegionOverlayForm((Bitmap)frozen.Clone(), new Rectangle(-800, 0, 800, 600));
                var selection = new Rectangle(left, 100, 400, 300);
                using (var region = overlay.RenderCaptureRegion(selection))
                    Assert.Equal(Color.Red.ToArgb(), region.GetPixel(100, 100).ToArgb());

                var window = new Bitmap(400, 300);
                using (var graphics = Graphics.FromImage(window)) graphics.Clear(Color.Lime);
                typeof(RegionOverlayForm).GetField("_capturedWindow", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(overlay, window); // Ownership transfers to the overlay.
                var annotations = (List<Annotation>)typeof(RegionOverlayForm)
                    .GetField("_undoStack", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(overlay)!;
                annotations.Add(new EraserFill(new Rectangle(left + 120, 120, 30, 30), Color.Yellow));
                annotations.Add(new BlurRect(new Rectangle(left + 180, 180, 60, 60)));
                using var result = overlay.RenderCaptureRegion(selection);
                Assert.Equal(new Size(400, 300), result.Size);
                Assert.Equal(Color.Yellow.ToArgb(), result.GetPixel(left + 130 - Math.Max(0, left), 30).ToArgb());
                Assert.Equal(Color.Red.ToArgb(), result.GetPixel(left + 200 - Math.Max(0, left), 100).ToArgb());
                Assert.Equal(Color.Red.ToArgb(), result.GetPixel(20, 200).ToArgb());
                done.TrySetResult();
            }
            catch (Exception ex) { done.TrySetException(ex); }
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }
}
