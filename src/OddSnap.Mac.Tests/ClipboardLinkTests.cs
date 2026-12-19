using OddSnap.Mac.Platform;
using Xunit;

namespace OddSnap.Mac.Tests;

public sealed class ClipboardLinkTests
{
    [Theory]
    [InlineData("capture")]
    [InlineData("user-copy")]
    [InlineData("preview-only-capture")]
    [InlineData("disabled-before")]
    [InlineData("disabled-after")]
    [InlineData("unchanged")]
    public void DelayedLinksRespectOwnershipAndPreferences(string change)
    {
        var clipboard = new VersionedClipboard();
        clipboard.WritePng([1]);
        var guard = new ClipboardLinkGuard(clipboard);
        var ticket = guard.Begin(change != "disabled-before");
        if (change is "capture" or "preview-only-capture")
            guard.NewCapture();
        if (change == "capture")
            clipboard.WritePng([2]);
        if (change == "user-copy")
            clipboard.WriteText("user text");
        var before = clipboard.Value;

        var copied = guard.TryCopy(ticket, "https://example.invalid/old-capture", change != "disabled-after");

        Assert.Equal(change == "unchanged", copied);
        Assert.Equal(change == "unchanged" ? "https://example.invalid/old-capture" : before, clipboard.Value);
    }

    [Fact]
    public void ASecondDelayedLinkCannotOverwriteTheFirst()
    {
        var clipboard = new VersionedClipboard();
        var guard = new ClipboardLinkGuard(clipboard);
        var a = guard.Begin(true);
        var b = guard.Begin(true);
        Assert.True(guard.TryCopy(b, "second", true));
        Assert.False(guard.TryCopy(a, "first", true));
        Assert.Equal("second", clipboard.Value);
    }

    private sealed class VersionedClipboard : IClipboardWriter
    {
        private long _version;
        public string? Value { get; private set; }
        public long? ChangeCount => _version;
        public bool WritePng(byte[] png) => WriteText("image:" + png[0]);
        public bool WriteText(string text) { Value = text; _version++; return true; }
        public bool WriteTextIfUnchanged(string text, long expectedChangeCount) =>
            _version == expectedChangeCount && WriteText(text);
    }
}
