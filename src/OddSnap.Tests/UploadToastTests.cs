using OddSnap.UI;
using Xunit;

namespace OddSnap.Tests;

public sealed class UploadToastTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UploadLinkRemainsAccessibleWithoutReplacingClipboard(bool historyEnabled)
    {
        var toast = ToastSpec.Uploaded("https://example.test/image", "capture.png", historyEnabled);
        Assert.Equal("https://example.test/image", toast.ClickActionUrl);
        Assert.Equal("capture.png", toast.FilePath);
        Assert.Equal(!historyEnabled, toast.AutoPin);
        if (!historyEnabled)
            Assert.DoesNotContain("History", toast.Body);
    }
}
