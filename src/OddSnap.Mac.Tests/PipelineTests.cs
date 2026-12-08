using OddSnap.Mac.Capture;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using OddSnap.Mac.UI;
using Xunit;

namespace OddSnap.Mac.Tests;

internal sealed class FakeClipboard : IClipboardWriter
{
    public byte[]? Png { get; private set; }
    public string? Text { get; private set; }

    public bool WritePng(byte[] png)
    {
        Png = png;
        return true;
    }

    public bool WriteText(string text)
    {
        Text = text;
        return true;
    }
}

public sealed class PipelineTests
{
    private static string WriteTemp(TempHome home, byte[] png)
    {
        var path = home.Paths.NewTemporaryCapturePath();
        File.WriteAllBytes(path, png);
        return path;
    }

    [Fact]
    public void SavesToTheFolderRecordsHistoryAndCopies()
    {
        using var home = new TempHome();
        var settings = new MacSettings { FileNameTemplate = "shot-{w}x{h}" };
        settings.Normalize(home.Paths);
        var clipboard = new FakeClipboard();
        var history = new MacHistory(home.Paths);
        history.Load();
        var pipeline = new CapturePipeline(home.Paths, () => settings, clipboard, history);
        var png = TestImages.Png(40, 30);
        var temp = WriteTemp(home, png);
        var capturedAt = new DateTime(2026, 12, 6, 10, 0, 0);

        var output = pipeline.Process(temp, capturedAt, "Safari");

        var expected = Path.Combine(home.Paths.DefaultSaveDirectory, "2026-12", "shot-40x30.png");
        Assert.Equal(expected, output.FilePath);
        Assert.True(File.Exists(expected));
        Assert.False(File.Exists(temp));
        Assert.True(output.SavedToFolder);
        Assert.True(output.Copied);
        Assert.Equal(png, clipboard.Png);
        Assert.Equal((40, 30), (output.Width, output.Height));
        var entry = Assert.Single(history.Entries);
        Assert.Equal(expected, entry.FilePath);

        // A second load reads the same row back from SQLite.
        var reloaded = new MacHistory(home.Paths);
        reloaded.Load();
        Assert.Equal(expected, Assert.Single(reloaded.Entries).FilePath);
    }

    [Fact]
    public void WithoutSaving_KeepsTheCaptureInTheHistoryFolder()
    {
        using var home = new TempHome();
        var settings = new MacSettings { SaveToFile = false, AfterCapture = AfterCaptureAction.PreviewOnly };
        settings.Normalize(home.Paths);
        var clipboard = new FakeClipboard();
        var history = new MacHistory(home.Paths);
        history.Load();
        var pipeline = new CapturePipeline(home.Paths, () => settings, clipboard, history);

        var output = pipeline.Process(WriteTemp(home, TestImages.Png(8, 8)), new DateTime(2026, 1, 2, 3, 4, 5, 6), null);

        Assert.StartsWith(Path.Combine(home.Paths.HistoryDirectory, "2026-01"), output.FilePath);
        Assert.False(output.SavedToFolder);
        Assert.False(output.Copied);
        Assert.Null(clipboard.Png);
        Assert.Single(history.Entries);
    }

    [Fact]
    public void WithNeitherSavingNorHistory_LeavesOnlyTheCachedCapture()
    {
        using var home = new TempHome();
        var settings = new MacSettings { SaveToFile = false, SaveHistory = false };
        settings.Normalize(home.Paths);
        var pipeline = new CapturePipeline(home.Paths, () => settings, new FakeClipboard(), null);
        var temp = WriteTemp(home, TestImages.Png(8, 8));

        var output = pipeline.Process(temp, DateTime.Now, null);

        Assert.Equal(temp, output.FilePath);
        Assert.False(Directory.Exists(home.Paths.DefaultSaveDirectory));
        Assert.False(Directory.Exists(home.Paths.HistoryDirectory));
    }

    [Fact]
    public void JpegSetting_WritesAJpeg()
    {
        using var home = new TempHome();
        var settings = new MacSettings { CaptureImageFormat = MacImageFormat.Jpeg, SaveInMonthlyFolders = false, SaveHistory = false };
        settings.Normalize(home.Paths);
        var pipeline = new CapturePipeline(home.Paths, () => settings, new FakeClipboard(), null);

        var output = pipeline.Process(WriteTemp(home, TestImages.Png(16, 16)), DateTime.Now, null);

        Assert.EndsWith(".jpg", output.FilePath);
        var bytes = File.ReadAllBytes(output.FilePath);
        Assert.Equal(0xFF, bytes[0]);
        Assert.Equal(0xD8, bytes[1]);
    }

    [Fact]
    public void EditedImage_ReplacesTheFileAndUpdatesHistory()
    {
        using var home = new TempHome();
        var settings = new MacSettings();
        settings.Normalize(home.Paths);
        var clipboard = new FakeClipboard();
        var history = new MacHistory(home.Paths);
        history.Load();
        var pipeline = new CapturePipeline(home.Paths, () => settings, clipboard, history);
        var output = pipeline.Process(WriteTemp(home, TestImages.Png(10, 10)), DateTime.Now, null);
        var edited = TestImages.Png(12, 9);

        var updated = pipeline.ReplaceWithEdited(output, edited, copy: true);

        Assert.Equal(edited, File.ReadAllBytes(output.FilePath));
        Assert.Equal((12, 9), (updated.Width, updated.Height));
        Assert.Equal(edited, clipboard.Png);
        Assert.Equal(12, Assert.Single(history.Entries).Width);
    }

    [Fact]
    public void HistoryRemove_DropsTheRowWithoutTouchingTheFile()
    {
        using var home = new TempHome();
        var history = new MacHistory(home.Paths);
        history.Load();
        var file = Path.Combine(home.Root, "keep.png");
        File.WriteAllBytes(file, TestImages.Png(5, 5));
        var entry = history.Add(file, 5, 5, DateTime.Now);

        history.Remove(entry, deleteFile: false);

        Assert.Empty(history.Entries);
        Assert.True(File.Exists(file));
        var reloaded = new MacHistory(home.Paths);
        reloaded.Load();
        Assert.Empty(reloaded.Entries);
    }

    [Fact]
    public void HistoryLoad_ForgetsCapturesWhoseFilesAreGone()
    {
        using var home = new TempHome();
        var history = new MacHistory(home.Paths);
        history.Load();
        var file = Path.Combine(home.Root, "gone.png");
        File.WriteAllBytes(file, TestImages.Png(5, 5));
        history.Add(file, 5, 5, DateTime.Now);
        File.Delete(file);

        var reloaded = new MacHistory(home.Paths);
        reloaded.Load();

        Assert.Empty(reloaded.Entries);
    }

    [Fact]
    public void FinderSafeNames_ReplaceColons() => Assert.Equal("10-30 shot", CapturePipeline.MakeFinderSafe("10:30 shot"));

    [Fact]
    public void CardStatus_SaysWhatHappened()
    {
        var output = new CaptureOutput("/x/shot.png", [], 1, 1, DateTime.Now, SavedToFolder: true, Copied: true, HistoryEntry: null);
        Assert.Equal("Copied to the clipboard, saved as shot.png.", CaptureCardWindow.StatusText(output, AfterCaptureAction.PreviewAndCopy));
        Assert.Equal("Not copied (preview only).", CaptureCardWindow.StatusText(output with { Copied = false, SavedToFolder = false }, AfterCaptureAction.PreviewOnly));
    }

    [Fact]
    public void EditsKeepTheOriginalFormatOrGoToANewPng()
    {
        using var home = new TempHome();
        string Name(string file) => Path.Combine(home.Root, file);
        Assert.Equal((Name("a.png"), MacImageFormat.Png), CapturePipeline.EditedTarget(Name("a.png")));
        Assert.Equal((Name("a.jpg"), MacImageFormat.Jpeg), CapturePipeline.EditedTarget(Name("a.jpg")));
        Assert.Equal((Name("a.JPEG"), MacImageFormat.Jpeg), CapturePipeline.EditedTarget(Name("a.JPEG")));
        Assert.Equal((Name("photo.png"), MacImageFormat.Png), CapturePipeline.EditedTarget(Name("photo.heic")));

        File.WriteAllBytes(Name("photo.png"), [1]);
        var (beside, format) = CapturePipeline.EditedTarget(Name("photo.heic"));
        Assert.Equal(MacImageFormat.Png, format);
        Assert.NotEqual(Name("photo.png"), beside);
        Assert.EndsWith(".png", beside);
        Assert.False(File.Exists(beside));
    }
}
