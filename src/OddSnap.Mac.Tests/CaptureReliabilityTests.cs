using OddSnap.Mac.Capture;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using Xunit;

namespace OddSnap.Mac.Tests;

public sealed class CaptureReliabilityTests
{
    [Fact]
    public void UnwritableSaveFolderStillCopiesAndKeepsTheCapture()
    {
        using var home = new TempHome();
        var obstruction = Path.Combine(home.Root, "not-a-directory");
        File.WriteAllText(obstruction, "file blocks directory creation");
        var settings = new MacSettings { SaveToFile = true, SaveHistory = false, SaveDirectory = obstruction };
        var clipboard = new FakeClipboard();
        var pipeline = new CapturePipeline(home.Paths, () => settings, clipboard, null);
        var png = TestImages.Png(20, 30);
        var path = home.Paths.NewTemporaryCapturePath();
        File.WriteAllBytes(path, png);

        var output = pipeline.Process(path, DateTime.Now, null);

        Assert.Equal(png, clipboard.Png);
        Assert.True(output.Copied);
        Assert.False(output.SavedToFolder);
        Assert.Equal(path, output.FilePath);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void HistoryFailureStillCopiesAndKeepsSavedFile()
    {
        using var home = new TempHome();
        Directory.CreateDirectory(home.Paths.HistoryDirectory);
        Directory.CreateDirectory(home.Paths.HistoryDatabasePath); // SQLite cannot open a directory.
        var settings = new MacSettings();
        settings.Normalize(home.Paths);
        var clipboard = new FakeClipboard();
        var pipeline = new CapturePipeline(home.Paths, () => settings, clipboard, new MacHistory(home.Paths));
        var path = home.Paths.NewTemporaryCapturePath();
        File.WriteAllBytes(path, TestImages.Png(20, 30));

        var output = pipeline.Process(path, DateTime.Now, null);

        Assert.True(output.Copied);
        Assert.True(output.SavedToFolder);
        Assert.NotNull(output.HistoryEntry); // History retains an in-memory entry when persistence fails.
        Assert.True(File.Exists(output.FilePath));
    }

    [Fact]
    public void RefusedClipboardStillSavesAndReportsFailure()
    {
        using var home = new TempHome();
        var settings = new MacSettings { SaveHistory = false };
        settings.Normalize(home.Paths);
        var pipeline = new CapturePipeline(home.Paths, () => settings, new RefusingClipboard(), null);
        var path = home.Paths.NewTemporaryCapturePath();
        File.WriteAllBytes(path, TestImages.Png(20, 30));

        var output = pipeline.Process(path, DateTime.Now, null);

        Assert.False(output.Copied);
        Assert.True(output.SavedToFolder);
        Assert.True(File.Exists(output.FilePath));
    }

    [Fact]
    public void HistoryFolderFailureStillCopiesAndRetainsTemporaryImage()
    {
        using var home = new TempHome();
        Directory.CreateDirectory(home.Paths.PicturesDirectory);
        File.WriteAllText(home.Paths.HistoryDirectory, "not a folder");
        var settings = new MacSettings { SaveToFile = false, SaveHistory = true };
        var clipboard = new FakeClipboard();
        var pipeline = new CapturePipeline(home.Paths, () => settings, clipboard, null);
        var path = home.Paths.NewTemporaryCapturePath();
        File.WriteAllBytes(path, TestImages.Png(20, 30));

        var output = pipeline.Process(path, DateTime.Now, null);

        Assert.True(output.Copied);
        Assert.Equal(path, output.FilePath);
        Assert.True(File.Exists(path));
    }

    [Theory]
    [InlineData(AfterCaptureAction.CopyToClipboard)]
    [InlineData(AfterCaptureAction.PreviewAndCopy)]
    [InlineData(AfterCaptureAction.PreviewOnly)]
    public void RepeatedCapturesRespectCopyPreference(AfterCaptureAction action)
    {
        using var home = new TempHome();
        var settings = new MacSettings { SaveToFile = false, SaveHistory = false, AfterCapture = action };
        var clipboard = new FakeClipboard();
        var pipeline = new CapturePipeline(home.Paths, () => settings, clipboard, null);
        for (var i = 1; i <= 30; i++)
        {
            var png = TestImages.Png(i, i + 1);
            var path = home.Paths.NewTemporaryCapturePath();
            File.WriteAllBytes(path, png);
            var output = pipeline.Process(path, DateTime.Now, null);
            Assert.Equal(action != AfterCaptureAction.PreviewOnly, output.Copied);
            if (action == AfterCaptureAction.PreviewOnly)
                Assert.Null(clipboard.Png);
            else
                Assert.Equal(png, clipboard.Png);
        }
    }

    private sealed class RefusingClipboard : IClipboardWriter
    {
        public bool WritePng(byte[] png) => false;
        public bool WriteText(string text) => false;
    }
}
