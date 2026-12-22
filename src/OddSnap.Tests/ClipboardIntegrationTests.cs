using System.Drawing;
using OddSnap.Services;
using Xunit;
using Clipboard = System.Windows.Forms.Clipboard;

namespace OddSnap.Tests;

[CollectionDefinition("Isolated clipboard", DisableParallelization = true)]
public sealed class ClipboardCollection;

[Collection("Isolated clipboard")]
public sealed class ClipboardIntegrationTests
{
    [Fact]
    public async Task RepeatedImageCopiesSurviveSourceDisposalAndRejectStaleUploadLinks()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("ODDSNAP_IT_CLIPBOARD") == "1"
            && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true",
            "Real clipboard checks run only on an explicitly enabled disposable GitHub runner.");
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                for (var i = 0; i < 20; i++)
                {
                    var color = Color.FromArgb(255, i * 10, 40, 120);
                    using (var source = new Bitmap(3, 2))
                    {
                        source.SetPixel(0, 0, color);
                        ClipboardService.CopyToClipboard(source);
                    }
                    // Read back after the original bitmap and encoding stream have gone away.
                    using var image = Clipboard.GetImage();
                    Assert.NotNull(image);
                    using var decoded = new Bitmap(image);
                    Assert.Equal(color.ToArgb(), decoded.GetPixel(0, 0).ToArgb());
                    Assert.True(Clipboard.ContainsData("PNG"));
                    using var png = Assert.IsAssignableFrom<Stream>(Clipboard.GetData("PNG"));
                    using var pngImage = new Bitmap(png);
                    Assert.Equal(color.ToArgb(), pngImage.GetPixel(0, 0).ToArgb());
                }

                // OCR, QR/barcode and color tools all use this text sink.
                foreach (var text in new[] { "benign OCR sample", "https://example.test/qr", "A1B2C3" })
                {
                    ClipboardService.CopyTextToClipboard(text);
                    Assert.Equal(text, Clipboard.GetText());
                }

                // Recording completion copies a file reference, not an image frame.
                var recording = Path.Combine(Path.GetTempPath(), "OddSnapClipboard_" + Guid.NewGuid().ToString("N") + ".gif");
                try
                {
                    File.WriteAllText(recording, "isolated file-drop sample, not an encoded recording");
                    ClipboardService.CopyFilesToClipboard(recording);
                    Assert.Equal(new[] { recording }, Clipboard.GetFileDropList().Cast<string>());
                    Assert.True(File.Exists(recording));
                }
                finally
                {
                    File.Delete(recording);
                }

                var token = ClipboardService.CaptureLinkToken();
                ClipboardService.CopyTextToClipboard("newer user copy");
                Assert.False(ClipboardService.TryCopyLink("https://example.test/stale", token));
                Assert.Equal("newer user copy", Clipboard.GetText());

                token = ClipboardService.CaptureLinkToken();
                ClipboardService.BeginCapture();
                Assert.False(ClipboardService.TryCopyLink("https://example.test/stale-capture", token));
                Assert.Equal("newer user copy", Clipboard.GetText());

                token = ClipboardService.CaptureLinkToken();
                Assert.True(ClipboardService.TryCopyLink("https://example.test/explicit", token));
                Assert.Equal("https://example.test/explicit", Clipboard.GetText());
                finished.SetResult();
            }
            catch (Exception ex)
            {
                finished.SetException(ex);
            }
            finally
            {
                // No clipboard from a real user is touched: this test is CI-only.
                try { Clipboard.Clear(); } catch (Exception) { }
            }
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(90), TestContext.Current.CancellationToken);
    }
}
