using OddSnap.Services;
using Xunit;

namespace OddSnap.Tests;

public sealed class CaptureTextResultFlowTests
{
    [Fact]
    public void OcrHistoryFailureStillPresentsRecognizedTextForCopy()
    {
        string? presented = null;
        CaptureTextResultFlow.Complete(
            () => throw new IOException("History storage unavailable"),
            () => presented = "benign OCR sample");
        Assert.Equal("benign OCR sample", presented);
    }

    [Fact]
    public void SuccessfulHistoryPresentsResultExactlyOnce()
    {
        var saved = false;
        var presentations = 0;
        CaptureTextResultFlow.Complete(() => saved = true, () =>
        {
            Assert.True(saved);
            presentations++;
        });
        Assert.Equal(1, presentations);
    }

    [Fact]
    public void PresentationFailureIsNotSwallowedOrRetried()
    {
        var expected = new InvalidOperationException("Presentation failed");
        var actual = Assert.Throws<InvalidOperationException>(() =>
            CaptureTextResultFlow.Complete(() => { }, () => throw expected));
        Assert.Same(expected, actual);
    }
}
