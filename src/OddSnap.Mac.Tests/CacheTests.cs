using OddSnap.Mac.Services;
using Xunit;

namespace OddSnap.Mac.Tests;

public sealed class CacheTests
{
    [Fact]
    public void ACacheOnlyCaptureGoesWhenItsLastUserIsDone()
    {
        using var home = new TempHome();
        var cache = new CacheFiles(home.Paths.CacheDirectory);
        Directory.CreateDirectory(cache.Directory);
        var capture = Path.Combine(cache.Directory, "capture-abc.png");
        File.WriteAllBytes(capture, [1]);

        // The card holds it; a tool from the card's More menu takes its own hold, then the card closes.
        var card = cache.Hold(capture);
        var tool = cache.Hold(capture);
        card.Dispose();
        Assert.True(File.Exists(capture));
        // A question about it (the sticker's "no subject" notice) holds it past the tool.
        var notice = cache.Hold(capture);
        tool.Dispose();
        Assert.True(File.Exists(capture));
        notice.Dispose();
        Assert.False(File.Exists(capture));
        Assert.False(cache.IsHeld(capture));
    }

    [Fact]
    public void DisposingAHoldTwiceCountsOnce()
    {
        using var home = new TempHome();
        var cache = new CacheFiles(home.Paths.CacheDirectory);
        Directory.CreateDirectory(cache.Directory);
        var capture = Path.Combine(cache.Directory, "capture-abc.png");
        File.WriteAllBytes(capture, [1]);
        var first = cache.Hold(capture);
        var second = cache.Hold(capture);
        first.Dispose();
        first.Dispose();
        Assert.True(File.Exists(capture));
        second.Dispose();
        Assert.False(File.Exists(capture));
    }

    [Fact]
    public void SavedFilesAreNeverDeleted()
    {
        using var home = new TempHome();
        var cache = new CacheFiles(home.Paths.CacheDirectory);
        var saved = Path.Combine(home.Root, "Pictures", "capture-looks-similar.png");
        Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
        File.WriteAllBytes(saved, [1]);
        Directory.CreateDirectory(cache.Directory);
        var other = Path.Combine(cache.Directory, "notes.txt");
        File.WriteAllBytes(other, [1]);

        cache.Hold(saved).Dispose();
        cache.Hold(other).Dispose();

        Assert.True(File.Exists(saved));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void TheSweepRemovesOnlyOddSnapTemporaries()
    {
        using var home = new TempHome();
        var cache = new CacheFiles(home.Paths.CacheDirectory);
        var dir = cache.Directory;
        Directory.CreateDirectory(Path.Combine(dir, "scroll-1"));
        Directory.CreateDirectory(Path.Combine(dir, "update-1", "unzipped"));
        foreach (var name in new[] { "capture-1.png", "capture-2.mp4", "translate-1.txt", "oddsnap.sock", "keep.txt" })
            File.WriteAllBytes(Path.Combine(dir, name), [1]);

        Assert.Equal(4, cache.Sweep(includeUpdates: false));
        Assert.Equal(["keep.txt", "oddsnap.sock", "update-1"], Directory.EnumerateFileSystemEntries(dir).Select(p => Path.GetFileName(p)!).Order().ToArray());

        Assert.Equal(1, cache.Sweep(includeUpdates: true));
        Assert.False(Directory.Exists(Path.Combine(dir, "update-1")));
        Assert.True(File.Exists(Path.Combine(dir, "oddsnap.sock")));
    }
}
