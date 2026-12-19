using OddSnap.Mac.Platform;
using Xunit;

namespace OddSnap.Mac.Tests;

public sealed class ClipboardCommitTests
{
    [Theory]
    [InlineData(false, false, true, 2)]
    [InlineData(false, true, false, 1)]
    [InlineData(true, false, false, 2)]
    public void RetryIsBoundedAndStopsWhenAnotherAppCopies(bool refuseBoth, bool otherAppCopies, bool success, int attempts)
    {
        long version = 0;
        var writes = 0;
        var result = ClipboardCommit.Try(() => version, () => ++version, () =>
        {
            writes++;
            if (writes == 1 && otherAppCopies) version++;
            return writes > 1 && !refuseBoth;
        });
        Assert.Equal(success, result);
        Assert.Equal(attempts, writes);
    }

    [Fact]
    public void StaleOwnerNeverClearsTheBoard()
    {
        var cleared = false;
        Assert.False(ClipboardCommit.Try(() => 10, () => { cleared = true; return 11; }, () => true, expected: 9));
        Assert.False(cleared);
    }
}
