using System.Text;
using Avalonia;
using OddSnap.Mac.Editing;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using Xunit;

namespace OddSnap.Mac.Tests;

public sealed class ServicesTests
{
    [Fact]
    public void Paths_FollowMacConventions()
    {
        var paths = new MacPaths("/Users/test");
        Assert.Equal("/Users/test/Library/Application Support/OddSnap/settings.json", paths.SettingsPath);
        Assert.Equal("/Users/test/Pictures/OddSnap", paths.DefaultSaveDirectory);
        Assert.Equal("/Users/test/Pictures/OddSnap History/history.db", paths.HistoryDatabasePath);
        Assert.Equal("/Users/test/Library/Logs/OddSnap", paths.LogDirectory);
        Assert.Throws<ArgumentException>(() => new MacPaths(" "));
    }

    [Fact]
    public void SettingsStore_RoundTripsAndRepairs()
    {
        using var home = new TempHome();
        var store = new MacSettingsStore(home.Paths, new InMemorySecretStore());

        var fresh = store.Load();
        Assert.Equal(home.Paths.DefaultSaveDirectory, fresh.SaveDirectory);
        Assert.Equal(OddSnap.Helpers.FileNameTemplate.DefaultTemplate, fresh.FileNameTemplate);

        fresh.JpegQuality = 400;
        fresh.FileNameTemplate = " ";
        fresh.Hotkeys["no-such-action"] = null;
        store.Save(fresh);
        var loaded = store.Load();
        Assert.Equal(100, loaded.JpegQuality);
        Assert.Equal(OddSnap.Helpers.FileNameTemplate.DefaultTemplate, loaded.FileNameTemplate);
        Assert.DoesNotContain("no-such-action", loaded.Hotkeys.Keys);
    }

    [Fact]
    public void SettingsStore_KeepsAnUnreadableFileAndStartsFresh()
    {
        using var home = new TempHome();
        Directory.CreateDirectory(home.Paths.DataDirectory);
        File.WriteAllText(home.Paths.SettingsPath, "{ not json");

        var settings = new MacSettingsStore(home.Paths, new InMemorySecretStore()).Load();

        Assert.True(settings.SaveToFile);
        Assert.True(File.Exists(home.Paths.SettingsPath + ".unreadable"));
    }

    [Fact]
    public void PngSize_ComesFromTheHeader()
    {
        Assert.True(ImageFiles.TryReadPngSize(TestImages.Png(123, 45), out var w, out var h));
        Assert.Equal((123, 45), (w, h));
        Assert.False(ImageFiles.TryReadPngSize(Encoding.ASCII.GetBytes("not a png at all, really"), out _, out _));
    }

    [Fact]
    public void Crc32_MatchesThePngSpec() => Assert.Equal(0xAE426082u, PngDensity.Crc32(Encoding.ASCII.GetBytes("IEND")));

    [Fact]
    public void PngDensity_IsCopiedToAnEditedImage()
    {
        // 144 dpi = 5669 pixels per metre, unit 1 (metre): what a Retina screenshot carries.
        byte[] retina = [0, 0, 0x16, 0x25, 0, 0, 0x16, 0x25, 1];
        var marked = PngDensity.WithPhys(TestImages.Png(6, 6), retina);
        Assert.Equal(retina, PngDensity.ReadPhys(marked));

        var edited = TestImages.Png(6, 6);
        var carried = PngDensity.WithPhys(edited, PngDensity.ReadPhys(marked));
        Assert.Equal(retina, PngDensity.ReadPhys(carried));
        Assert.True(ImageFiles.TryReadPngSize(carried, out var w, out _));
        Assert.Equal(6, w);

        // Replacing keeps a single pHYs chunk.
        byte[] other = [0, 0, 0x0B, 0x13, 0, 0, 0x0B, 0x13, 1];
        var replaced = PngDensity.WithPhys(carried, other);
        Assert.Equal(other, PngDensity.ReadPhys(replaced));
        Assert.Equal(carried.Length, replaced.Length);

        Assert.Same(edited, PngDensity.WithPhys(edited, null));
    }

    [Fact]
    public void ArrowHead_IsSymmetricBehindTheTip()
    {
        var (left, right) = AnnotationGeometry.ArrowHead(new Point(0, 0), new Point(100, 0), 4);
        Assert.True(left.X < 100 && right.X < 100);
        Assert.Equal(left.X, right.X, 6);
        Assert.Equal(-left.Y, right.Y, 6);
        Assert.Equal((new Point(5, 5), new Point(5, 5)), AnnotationGeometry.ArrowHead(new Point(5, 5), new Point(5, 5), 4));
    }

    [Fact]
    public void FitRect_CentresWithoutEnlarging()
    {
        Assert.Equal(new Rect(50, 25, 100, 50), AnnotationGeometry.FitRect(new Size(100, 50), new Size(200, 100)));
        Assert.Equal(new Rect(0, 25, 200, 50), AnnotationGeometry.FitRect(new Size(400, 100), new Size(200, 100)));
        Assert.Equal(default, AnnotationGeometry.FitRect(new Size(0, 50), new Size(200, 100)));
    }

    [Fact]
    public void Annotations_IgnoreAccidentalClicks()
    {
        var red = Avalonia.Media.Colors.Red;
        Assert.False(AnnotationGeometry.IsMeaningful(new ArrowAnnotation(new Point(1, 1), new Point(2, 2), red, 3)));
        Assert.True(AnnotationGeometry.IsMeaningful(new ArrowAnnotation(new Point(1, 1), new Point(20, 2), red, 3)));
        Assert.False(AnnotationGeometry.IsMeaningful(new RedactAnnotation(new Rect(0, 0, 1, 40))));
        Assert.True(AnnotationGeometry.IsMeaningful(new RectangleAnnotation(AnnotationGeometry.Normalize(new Point(10, 10), new Point(0, 0)), red, 3)));
        Assert.Equal(new Rect(0, 0, 10, 10), AnnotationGeometry.Normalize(new Point(10, 10), new Point(0, 0)));
    }

    [Fact]
    public async Task SingleInstance_HandsArgumentsToTheRunningCopy()
    {
        var socket = Path.Combine(Path.GetTempPath(), $"osn-{Guid.NewGuid():N}"[..16] + ".sock");
        using var first = new SingleInstance(socket);
        var received = new TaskCompletionSource<string[]>();
        first.Listen(args => received.TrySetResult(args));

        var second = new SingleInstance(socket);
        Assert.True(second.TryForward(["--capture", "window"]));

        var args = await received.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(["--capture", "window"], args);
    }

    [Fact]
    public void SingleInstance_WithNobodyListening_StartsNormally()
    {
        var socket = Path.Combine(Path.GetTempPath(), $"osn-{Guid.NewGuid():N}"[..16] + ".sock");
        Assert.False(new SingleInstance(socket).TryForward(["--history"]));
    }
}
