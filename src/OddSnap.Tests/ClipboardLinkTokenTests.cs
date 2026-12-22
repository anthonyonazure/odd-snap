using OddSnap.Services;
using Xunit;

namespace OddSnap.Tests;

public sealed class ClipboardLinkTokenTests
{
    [Theory]
    [InlineData(42u, 7L, true)]
    [InlineData(43u, 7L, false)]
    [InlineData(42u, 8L, false)]
    [InlineData(0u, 7L, false)]
    public void DelayedLinkRequiresUnchangedClipboardAndCapture(uint sequence, long generation, bool expected)
    {
        Assert.Equal(expected, new ClipboardLinkToken(42, 7).Matches(sequence, generation));
    }

    [Fact]
    public void InaccessibleClipboardNeverGrantsOwnership()
    {
        Assert.False(new ClipboardLinkToken(0, 7).Matches(0, 7));
    }
}
