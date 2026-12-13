using OddSnap.Mac.Capture;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using OddSnap.Services;
using SkiaSharp;
using Xunit;

namespace OddSnap.Mac.Tests;

public sealed class NativeEngineTests
{
    [Fact]
    public void AreaUsesTheOverlayAndCapturesOnRelease()
    {
        var args = NativeCaptureEngine.BuildArguments(new CaptureRequest(CaptureKind.Area, "/tmp/a.png", true, false));
        Assert.Equal(["overlay", "--mode", "area", "--out", "/tmp/a.png", "--timeout", "300"], args);
    }

    [Fact]
    public void WindowAndFullScreenUseTheirOwnCommands()
    {
        var window = NativeCaptureEngine.BuildArguments(new CaptureRequest(CaptureKind.Window, "/tmp/w.png", true, true) { Script = "window:10,10" });
        Assert.Equal(["overlay", "--mode", "window", "--out", "/tmp/w.png", "--timeout", "300", "--shadow", "--script", "window:10,10"], window);
        var full = NativeCaptureEngine.BuildArguments(new CaptureRequest(CaptureKind.FullScreen, "/tmp/f.png", true, false) { Script = "rect:1,1,1,1" });
        Assert.Equal(["capture-display", "--out", "/tmp/f.png"], full);
    }

    [Fact]
    public void ResultsMapToOutcomes()
    {
        using var home = new TempHome();
        var path = Path.Combine(home.Root, "shot.png");
        File.WriteAllBytes(path, TestImages.Png(3, 3));

        Assert.Equal(CaptureOutcome.Cancelled, NativeCaptureEngine.Interpret(NativeResult.Parse("""{"status":"cancelled","reason":"escape"}""")!, path).Outcome);
        var failed = NativeCaptureEngine.Interpret(NativeResult.Parse("""{"status":"error","error":"no display"}""")!, path);
        Assert.Equal(CaptureOutcome.Failed, failed.Outcome);
        Assert.Equal("no display", failed.Error);
        var ok = NativeCaptureEngine.Interpret(NativeResult.Parse($$"""{"status":"ok","path":"{{path}}"}""")!, path);
        Assert.Equal(CaptureOutcome.Captured, ok.Outcome);
        Assert.Equal(CaptureOutcome.Failed, NativeCaptureEngine.Interpret(NativeResult.Parse("""{"status":"ok","path":"/nope.png"}""")!, "/nope.png").Outcome);
    }

    [Fact]
    public void ParseIgnoresNoiseAndReadsFields()
    {
        Assert.Null(NativeResult.Parse("2026-12-07 log line"));
        Assert.Null(NativeResult.Parse("{broken"));
        var result = NativeResult.Parse("""{"status":"ok","frames":["/a.png","/b.png"],"scale":2,"main":true,"hex":"#FF0000"}""")!;
        Assert.True(result.Ok);
        Assert.Equal(["/a.png", "/b.png"], result.Strings("frames"));
        Assert.Equal(2, result.Number("scale"));
        Assert.True(result.Bool("main"));
        Assert.Equal("#FF0000", result.String("hex"));
        Assert.Null(result.String("missing"));
    }

    [Fact]
    public void RecordingArgumentsFollowTheSelectionAndSettings()
    {
        var settings = new MacSettings { RecordingFps = 24, RecordDesktopAudio = true, RecordMicrophone = true };
        var area = NativeResult.Parse("""{"status":"ok","kind":"area","x":10,"y":20.5,"width":300,"height":200}""")!;
        var args = AppController.RecordArguments(area, "/tmp/r.mp4", settings);
        Assert.Equal(["record", "--out", "/tmp/r.mp4", "--timeout", "14400", "--fps", "24", "--system-audio", "--microphone",
            "--x", "10", "--y", "20.5", "--width", "300", "--height", "200"], args);

        var window = NativeResult.Parse("""{"status":"ok","kind":"window","windowId":4242}""")!;
        var windowArgs = AppController.RecordArguments(window, "/tmp/r.mp4", new MacSettings());
        Assert.Equal(["--window", "4242"], windowArgs.Skip(windowArgs.Count - 2));
        Assert.DoesNotContain("--microphone", windowArgs);
    }

    [Fact]
    public void StickersTellNoSubjectApartFromFailures()
    {
        Assert.Equal(["subject", "--in", "/tmp/i.png", "--out", "/tmp/o.png", "--stroke"],
            AppController.StickerArguments("/tmp/i.png", "/tmp/o.png", stroke: true, shadow: false, wholePicture: false));
        Assert.Equal(["subject", "--in", "/tmp/i.png", "--out", "/tmp/o.png", "--shadow", "--whole"],
            AppController.StickerArguments("/tmp/i.png", "/tmp/o.png", stroke: false, shadow: true, wholePicture: true));
        Assert.True(AppController.IsNoSubject(NativeResult.Parse("""{"status":"error","error":"No subject","code":"no-subject"}""")!));
        Assert.False(AppController.IsNoSubject(NativeResult.Parse("""{"status":"error","error":"Could not read /tmp/i.png."}""")!));
    }

    [Fact]
    public void ToolHelpersFormatResults()
    {
        Assert.Equal("120 × 45 px, 128 px long", AppController.RulerText(120, 45, 128.2));
        Assert.Equal("0:07", AppController.FormatDuration(7.4));
        Assert.Equal("1:02:03", AppController.FormatDuration(3723));
        var codes = AppController.ReadCodes(NativeResult.Parse("""{"status":"ok","codes":[{"text":"https://example.com","format":"VNBarcodeSymbologyQR"},{"text":""}]}""")!);
        Assert.Equal([("https://example.com", "VNBarcodeSymbologyQR")], codes);
    }

    [Theory]
    [InlineData("https://i.imgur.com/a.png", true)]
    [InlineData("http://example.com/x", true)]
    [InlineData("file:///Applications/Calculator.app", false)]
    [InlineData("x-apple.systempreferences:com.apple.preference.security", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("not a link", false)]
    [InlineData(null, false)]
    public void OnlyWebLinksAreOpened(string? link, bool opens) => Assert.Equal(opens, AppController.IsWebLink(link));

    [Fact]
    public void LensUsesOnlyTheChosenHostAndNeverFallsBack()
    {
        var settings = new UploadSettings { AiChatUploadDestination = UploadDestination.Imgur };
        Assert.True(AppController.LensHostChosen(settings));
        Assert.Equal([UploadDestination.Imgur], AppController.LensCandidates(settings));
        settings.AiChatUploadDestination = UploadDestination.Catbox;
        Assert.Equal([UploadDestination.Catbox], AppController.LensCandidates(settings));
    }

    [Theory]
    [InlineData(UploadDestination.TempHosts)]
    [InlineData(UploadDestination.None)]
    [InlineData(UploadDestination.AiChat)]
    public void LensAsksBeforeUsingATemporaryHostNobodyChose(UploadDestination unchosen)
    {
        var settings = new UploadSettings { AiChatUploadDestination = unchosen };
        Assert.False(AppController.LensHostChosen(settings));
        var candidates = AppController.LensCandidates(settings);
        Assert.Equal([UploadDestination.Litterbox, UploadDestination.TmpFiles, UploadDestination.Uguu], candidates);
        Assert.DoesNotContain(UploadDestination.Catbox, candidates);
        Assert.DoesNotContain(UploadDestination.TempHosts, candidates);
    }

    [Theory]
    [InlineData(new[] { "--tool", "ocr" }, "ocr", null)]
    [InlineData(new[] { "--tool", "Picker", "--script", "point:5,6" }, "picker", "point:5,6")]
    public void LaunchCommandReadsToolsAndScripts(string[] args, string tool, string? script)
    {
        var command = LaunchCommand.Parse(args);
        Assert.Equal(LaunchAction.Tool, command.Action);
        Assert.Equal(tool, command.ToolName);
        Assert.Equal(script, command.Script);
    }

    [Fact]
    public void NewSettingsAreRepaired()
    {
        var settings = new MacSettings { LegacyReleaseCaptureDelayMs = 77, UpscaleFactor = 3, RecordingFps = 500, ScrollMaxFrames = 0, TranslateTo = " " };
        settings.Normalize(new MacPaths("/Users/test"));
        Assert.False(settings.ConfirmSelectionWithEnter);
        Assert.Null(settings.LegacyReleaseCaptureDelayMs);
        Assert.Equal(2, settings.UpscaleFactor);
        Assert.Equal(60, settings.RecordingFps);
        Assert.Equal(2, settings.ScrollMaxFrames);
        Assert.Equal("en", settings.TranslateTo);
    }

    [Fact]
    public void HistoryKeepsTextColoursAndCodes()
    {
        using var home = new TempHome();
        var history = new MacHistory(home.Paths);
        history.Load();
        history.AddOcr("Hello");
        history.AddColor("#336699");
        history.AddCode("https://example.com", "QR");

        var reloaded = new MacHistory(home.Paths);
        reloaded.Load();
        Assert.Equal("Hello", Assert.Single(reloaded.OcrEntries).Text);
        Assert.Equal("#336699", Assert.Single(reloaded.ColorEntries).Hex);
        Assert.Equal("QR", Assert.Single(reloaded.CodeEntries).Format);
    }

    [Fact]
    public void AFileTheTrashRefusesStaysInHistory()
    {
        using var home = new TempHome();
        var history = new MacHistory(home.Paths);
        history.Load();
        var file = Path.Combine(home.Root, "shot.png");
        File.WriteAllBytes(file, TestImages.Png(3, 3));
        var entry = history.Add(file, 3, 3, DateTime.Now)!;

        Assert.False(history.Remove(entry, deleteFile: true, moveToTrash: _ => false));
        Assert.Single(history.Entries);
        Assert.True(history.Remove(entry, deleteFile: true, moveToTrash: _ => true));
        Assert.Empty(history.Entries);
    }
}

public sealed class StitcherTests
{
    /// <summary>A tall page with a sticky header and footer, and frames scrolled through it.</summary>
    private static (SKBitmap Page, List<SKBitmap> Frames) MakePage(int width, int header, int footer, int bodyHeight, int frameHeight, int step)
    {
        var random = new Random(42);
        var body = new SKBitmap(width, bodyHeight);
        for (var y = 0; y < bodyHeight; y++)
        {
            // Rows of varied "text": blocks of colour that differ from row to row.
            var seed = random.Next(256);
            for (var x = 0; x < width; x++)
            {
                var v = (byte)((seed + x * 7 + (x / 13) * 31 + y * 3) % 256);
                body.SetPixel(x, y, new SKColor(v, (byte)(255 - v), (byte)((v * 3) % 256)));
            }
        }

        SKBitmap? Band(int h, byte shade)
        {
            if (h == 0)
                return null;
            var band = new SKBitmap(width, h);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < width; x++)
                    band.SetPixel(x, y, new SKColor(shade, (byte)(x % 200), (byte)(y * 9 % 255)));
            return band;
        }

        using var top = Band(header, 30);
        using var bottom = Band(footer, 220);
        var view = frameHeight - header - footer;
        var frames = new List<SKBitmap>();
        for (var offset = 0; offset + view <= bodyHeight; offset += step)
        {
            var frame = new SKBitmap(width, frameHeight);
            using var canvas = new SKCanvas(frame);
            if (top is not null) canvas.DrawBitmap(top, 0, 0);
            canvas.DrawBitmap(body, new SKRect(0, offset, width, offset + view), new SKRect(0, header, width, header + view));
            if (bottom is not null) canvas.DrawBitmap(bottom, 0, header + view);
            frames.Add(frame);
        }

        var lastOffset = (frames.Count - 1) * step;
        var page = new SKBitmap(width, header + lastOffset + view + footer);
        using (var canvas = new SKCanvas(page))
        {
            if (top is not null) canvas.DrawBitmap(top, 0, 0);
            canvas.DrawBitmap(body, new SKRect(0, 0, width, lastOffset + view), new SKRect(0, header, width, header + lastOffset + view));
            if (bottom is not null) canvas.DrawBitmap(bottom, 0, header + lastOffset + view);
        }

        body.Dispose();
        return (page, frames);
    }

    [Fact]
    public void JoinsFramesIntoThePageKeepingStickyBandsOnce()
    {
        var (page, frames) = MakePage(width: 160, header: 24, footer: 18, bodyHeight: 900, frameHeight: 300, step: 170);
        var result = ScrollStitcher.Stitch(frames);

        Assert.NotNull(result.Image);
        Assert.Equal(frames.Count, result.FramesUsed);
        Assert.Equal(page.Height, result.Image!.Height);
        for (var y = 0; y < page.Height; y += 7)
            for (var x = 0; x < 120; x += 11)
                Assert.Equal(page.GetPixel(x, y), result.Image.GetPixel(x, y));

        page.Dispose();
        result.Image.Dispose();
        frames.ForEach(f => f.Dispose());
    }

    [Fact]
    public void ToleratesSmallDifferencesBetweenFrames()
    {
        var (page, frames) = MakePage(width: 160, header: 0, footer: 0, bodyHeight: 700, frameHeight: 260, step: 150);
        // Real frames differ slightly: brighten one frame a touch.
        var tweaked = frames[1];
        for (var y = 0; y < tweaked.Height; y++)
            for (var x = 0; x < tweaked.Width; x++)
            {
                var c = tweaked.GetPixel(x, y);
                tweaked.SetPixel(x, y, new SKColor((byte)Math.Min(255, c.Red + 2), c.Green, c.Blue));
            }

        var result = ScrollStitcher.Stitch(frames);
        Assert.Equal(frames.Count, result.FramesUsed);
        Assert.Equal(page.Height, result.Image!.Height);
        page.Dispose();
        result.Image.Dispose();
        frames.ForEach(f => f.Dispose());
    }

    [Fact]
    public void SkipsAFrameThatDoesNotLineUp()
    {
        var (_, frames) = MakePage(width: 120, header: 0, footer: 0, bodyHeight: 600, frameHeight: 200, step: 120);
        using var unrelated = new SKBitmap(120, 200);
        unrelated.Erase(SKColors.Black);
        var mixed = new List<SKBitmap> { frames[0], unrelated, frames[1] };
        var result = ScrollStitcher.Stitch(mixed);
        Assert.Equal(1, result.FramesSkipped);
        Assert.Equal(2, result.FramesUsed);
        result.Image?.Dispose();
        frames.ForEach(f => f.Dispose());
    }

    [Fact]
    public void FramesAreReadOneAtATime()
    {
        var (page, frames) = MakePage(width: 120, header: 10, footer: 6, bodyHeight: 900, frameHeight: 200, step: 70);
        using var whole = ScrollStitcher.Stitch(frames).Image!;
        var created = new List<SKBitmap>();
        var mostAlive = 0;
        SKBitmap Load(int i)
        {
            var copy = frames[i].Copy();
            mostAlive = Math.Max(mostAlive, created.Count(b => b.Handle != IntPtr.Zero) + 1);
            created.Add(copy);
            return copy;
        }

        var result = ScrollStitcher.Stitch(frames.Count, Load, ownsFrames: true);
        using var image = result.Image!;

        Assert.Equal(1, mostAlive);
        Assert.All(created, b => Assert.Equal(IntPtr.Zero, b.Handle));
        Assert.Equal(whole.Height, image.Height);
        Assert.False(result.Truncated);
        page.Dispose();
        frames.ForEach(f => f.Dispose());
    }

    [Fact]
    public void AnOverlongPageStopsAtTheSizeLimitAndSaysSo()
    {
        var (page, frames) = MakePage(width: 120, header: 0, footer: 0, bodyHeight: 900, frameHeight: 200, step: 70);
        var limit = 120L * 400;

        var result = ScrollStitcher.Stitch(frames.Count, i => frames[i], ownsFrames: false, maxPixels: limit);
        using var image = result.Image!;

        Assert.True(result.Truncated);
        Assert.True(image.Height <= 400);
        Assert.Contains(result.Notes, n => n.Contains("size limit"));
        page.Dispose();
        frames.ForEach(f => f.Dispose());
    }

    /// <summary>
    /// A feed like X: still side columns on a black page, a middle column that scrolls, and optionally
    /// a "video" (page rows <paramref name="videoTop"/> to <paramref name="videoBottom"/>) whose picture
    /// changes in every frame. With <paramref name="step"/> 0 the view never moves.
    /// </summary>
    private static (SKBitmap Page, List<SKBitmap> Frames) MakeFeed(int frames, int step, int videoTop = -1, int videoBottom = -1)
    {
        const int width = 240, frameHeight = 200, left = 60, right = 180;
        var random = new Random(7);
        var pageHeight = frameHeight + (frames - 1) * step;
        var middle = new SKBitmap(right - left, pageHeight);
        for (var y = 0; y < pageHeight; y++)
        {
            // Lines of "text" with gaps, like posts.
            var text = y % 24 < 16;
            var seed = random.Next(256);
            for (var x = 0; x < middle.Width; x++)
            {
                var v = text && (x / 5 + seed) % 3 != 0 ? (byte)((seed + x * 11 + y * 5) % 200 + 40) : (byte)0;
                middle.SetPixel(x, y, new SKColor(v, v, (byte)(v / 2)));
            }
        }

        SKColor Side(int x, int y) => (y / 30 % 2 == 0 && x % 40 > 8 && x % 40 < 30) ? new SKColor(200, 200, 210) : SKColors.Black;

        var list = new List<SKBitmap>();
        for (var i = 0; i < frames; i++)
        {
            var frame = new SKBitmap(width, frameHeight);
            for (var y = 0; y < frameHeight; y++)
            {
                var pageY = i * step + y;
                for (var x = 0; x < width; x++)
                {
                    if (x < left || x >= right)
                        frame.SetPixel(x, y, Side(x, y));
                    else if (pageY >= videoTop && pageY < videoBottom && x >= left + 10 && x < right - 10)
                        frame.SetPixel(x, y, new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
                    else
                        frame.SetPixel(x, y, middle.GetPixel(x - left, pageY));
                }
            }

            list.Add(frame);
        }

        var page = new SKBitmap(width, pageHeight);
        for (var y = 0; y < pageHeight; y++)
            for (var x = 0; x < width; x++)
                page.SetPixel(x, y, x < left || x >= right ? SKColors.Black : middle.GetPixel(x - left, y));
        middle.Dispose();
        return (page, list);
    }

    [Fact]
    public void JoinsTheMovingMiddleWhenSideColumnsStayStill()
    {
        var (page, frames) = MakeFeed(frames: 6, step: 140);
        var result = ScrollStitcher.Stitch(frames);
        using var image = result.Image!;

        Assert.Equal(frames.Count, result.FramesUsed);
        Assert.Equal(page.Height, image.Height);
        Assert.NotNull(result.MovingPart);
        // The middle is the page; below the first frame the sides are plain background, not repeats.
        for (var y = 0; y < page.Height; y += 5)
            for (var x = 70; x < 170; x += 9)
                Assert.Equal(page.GetPixel(x, y), image.GetPixel(x, y));
        for (var y = 260; y < page.Height; y += 7)
            Assert.Equal(SKColors.Black, image.GetPixel(20, y));
        Assert.Equal(frames[0].GetPixel(20, 5), image.GetPixel(20, 5));
        page.Dispose();
        frames.ForEach(f => f.Dispose());
    }

    [Fact]
    public void APlayingVideoInTheOverlapDoesNotStopTheJoin()
    {
        // The second step's overlap (page rows 280 to 340) is mostly video.
        var (page, frames) = MakeFeed(frames: 6, step: 140, videoTop: 286, videoBottom: 334);
        var result = ScrollStitcher.Stitch(frames);
        using var image = result.Image!;

        Assert.Equal(frames.Count, result.FramesUsed);
        Assert.Equal(0, result.FramesUnmatched);
        Assert.Equal(page.Height, image.Height);
        for (var y = 0; y < page.Height; y += 5)
        {
            if (y is >= 286 and < 334)
                continue;
            for (var x = 70; x < 170; x += 9)
                Assert.Equal(page.GetPixel(x, y), image.GetPixel(x, y));
        }

        page.Dispose();
        frames.ForEach(f => f.Dispose());
    }

    [Fact]
    public void BouncingAtTheEndOfThePageAddsNothing()
    {
        // Past the end, each scroll makes the page bounce: the view moves up a few rows and back.
        var (page, frames) = MakeFeed(frames: 6, step: 140, videoTop: 286, videoBottom: 334);
        var last = frames[^1];
        for (var i = 0; i < 10; i++)
        {
            var lift = i % 2 == 0 ? 6 + i : 0;
            var bounce = new SKBitmap(last.Width, last.Height);
            bounce.Erase(SKColors.Black);
            using (var canvas = new SKCanvas(bounce))
                canvas.DrawBitmap(last, new SKRect(0, lift, last.Width, last.Height), new SKRect(0, 0, last.Width, last.Height - lift));
            frames.Add(bounce);
        }

        var result = ScrollStitcher.Stitch(frames);
        using var image = result.Image!;

        Assert.Equal(0, result.FramesUnmatched);
        Assert.False(result.StoppedEarly);
        Assert.InRange(image.Height, page.Height, page.Height + 6);
        for (var y = 0; y < page.Height; y += 5)
        {
            if (y is >= 286 and < 334)
                continue;
            for (var x = 70; x < 170; x += 9)
                Assert.Equal(page.GetPixel(x, y), image.GetPixel(x, y));
        }

        page.Dispose();
        frames.ForEach(f => f.Dispose());
    }

    [Fact]
    public void FramesThatStopLiningUpPartWaySaySo()
    {
        var (page, frames) = MakeFeed(frames: 6, step: 140);
        var random = new Random(5);
        for (var i = 3; i < frames.Count; i++)
        {
            // From the fourth frame on, something else entirely.
            for (var y = 0; y < frames[i].Height; y++)
                for (var x = 0; x < frames[i].Width; x++)
                    frames[i].SetPixel(x, y, new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
        }

        var result = ScrollStitcher.Stitch(frames);

        Assert.Equal(3, result.FramesUsed);
        Assert.True(result.StoppedEarly);
        Assert.False(result.NothingJoined);
        result.Image?.Dispose();
        page.Dispose();
        frames.ForEach(f => f.Dispose());
    }

    [Fact]
    public void OnlyAVideoChangingIsNotAScroll()
    {
        var (page, frames) = MakeFeed(frames: 4, step: 0, videoTop: 40, videoBottom: 120);
        var result = ScrollStitcher.Stitch(frames);

        Assert.Equal(1, result.FramesUsed);
        Assert.Equal(0, result.FramesUnmatched);
        Assert.False(result.NothingJoined);
        result.Image?.Dispose();
        page.Dispose();
        frames.ForEach(f => f.Dispose());
    }

    [Fact]
    public void FramesThatNeverLineUpJoinNothing()
    {
        var (_, first) = MakeFeed(frames: 1, step: 0);
        using var other = new SKBitmap(240, 200);
        var random = new Random(3);
        for (var y = 0; y < 200; y++)
            for (var x = 0; x < 240; x++)
                other.SetPixel(x, y, new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
        var result = ScrollStitcher.Stitch([first[0], other]);

        Assert.True(result.NothingJoined);
        Assert.Equal(1, result.FramesUnmatched);
        result.Image?.Dispose();
        first.ForEach(f => f.Dispose());
    }

    [Fact]
    public void BlankOverlapCannotTellTheShift()
    {
        var blank = Enumerable.Range(0, 50).Select(_ => Enumerable.Repeat((byte)240, 96).ToArray()).ToArray();
        Assert.Null(ScrollStitcher.FindShift(blank, blank, 0, 0, 50));
    }
}

public sealed class UpdateAndLanguageTests
{
    private const string Releases = """
    [
      {"tag_name":"v0.9.5","draft":false,"prerelease":false,"body":"Windows","html_url":"https://github.com/anthonyonazure/odd-snap/releases/tag/v0.9.5",
       "assets":[{"name":"App-OddSnap-Setup-x64.exe","browser_download_url":"https://github.com/anthonyonazure/odd-snap/releases/download/v0.9.5/App-OddSnap-Setup-x64.exe"}]},
      {"tag_name":"mac-v0.9.3","draft":false,"prerelease":false,"body":"Mac notes","html_url":"https://github.com/anthonyonazure/odd-snap/releases/tag/mac-v0.9.3",
       "assets":[{"name":"OddSnap-0.9.3-macos-arm64.zip","browser_download_url":"https://github.com/anthonyonazure/odd-snap/releases/download/mac-v0.9.3/OddSnap-0.9.3-macos-arm64.zip"},
                 {"name":"OddSnap-0.9.3-macos-arm64.zip.sig","browser_download_url":"https://github.com/anthonyonazure/odd-snap/releases/download/mac-v0.9.3/OddSnap-0.9.3-macos-arm64.zip.sig"},
                 {"name":"OddSnap-0.9.3-macos-x64.zip","browser_download_url":"https://github.com/anthonyonazure/odd-snap/releases/download/mac-v0.9.3/OddSnap-0.9.3-macos-x64.zip"},
                 {"name":"OddSnap-0.9.3-macos-x64.zip.sig","browser_download_url":"https://github.com/anthonyonazure/odd-snap/releases/download/mac-v0.9.3/OddSnap-0.9.3-macos-x64.zip.sig"}]},
      {"tag_name":"mac-v0.9.4","draft":true,"prerelease":false,"assets":[{"name":"OddSnap-0.9.4-macos-arm64.zip","browser_download_url":"https://github.com/anthonyonazure/odd-snap/releases/download/mac-v0.9.4/OddSnap-0.9.4-macos-arm64.zip"}]},
      {"tag_name":"mac-v1.0.0","draft":false,"prerelease":false,"assets":[{"name":"OddSnap-1.0.0-macos-arm64.zip","browser_download_url":"https://evil.example.com/OddSnap-1.0.0-macos-arm64.zip"}]}
    ]
    """;

    [Fact]
    public void PicksTheNewestMacReleaseForThisChip()
    {
        var release = UpdateChecker.PickUpdate(Releases, new Version(0, 9, 1), "arm64");
        Assert.NotNull(release);
        Assert.Equal(new Version(0, 9, 3), release!.Version);
        Assert.Equal("OddSnap-0.9.3-macos-arm64.zip", release.AssetName);
        Assert.Null(UpdateChecker.PickUpdate(Releases, new Version(0, 9, 3), "arm64"));
        Assert.Equal("OddSnap-0.9.3-macos-x64.zip", UpdateChecker.PickUpdate(Releases, new Version(0, 9, 1), "x64")!.AssetName);
    }

    [Fact]
    public void IgnoresWindowsTagsDraftsAndForeignDownloads()
    {
        Assert.Null(UpdateChecker.ParseTag("v0.9.5"));
        Assert.Equal(new Version(1, 2, 0), UpdateChecker.ParseTag("mac-v1.2"));
        Assert.Equal(new Version(1, 2, 3), UpdateChecker.ParseTag("mac-v1.2.3-beta"));
        Assert.False(UpdateChecker.IsTrustedDownload("https://evil.example.com/a.zip"));
        Assert.False(UpdateChecker.IsTrustedDownload("http://github.com/anthonyonazure/odd-snap/releases/download/x/a.zip"));
        Assert.False(UpdateChecker.IsTrustedDownload("https://github.com/jasperdevs/odd-snap/releases/download/v1/a.zip"));
        Assert.True(UpdateChecker.IsDue(null, DateTime.UtcNow));
        Assert.False(UpdateChecker.IsDue(DateTime.UtcNow.AddHours(-2), DateTime.UtcNow));
    }

    [Theory]
    [InlineData(null, "de-AT", "de")]
    [InlineData("", "zh-Hant-TW", "zh-Hant")]
    [InlineData("", "zh-CN", "zh-Hans")]
    [InlineData("", "pt-PT", "pt-PT")]
    [InlineData("", "pt", "pt-BR")]
    [InlineData("", "nn-NO", "nb")]
    [InlineData("fr", "de", "fr")]
    [InlineData("", "xx", "en")]
    [InlineData("", null, "en")]
    public void LanguageFilesAreMatchedToTheMacLanguage(string? setting, string? mac, string expected) =>
        Assert.Equal(expected, L.Resolve(setting, mac));

    [Fact]
    public void EveryLanguageHasAFileFromTheWindowsApp()
    {
        foreach (var code in L.LanguageCodes)
            Assert.True(File.Exists(Path.Combine(L.Directory, code + ".json")), code);
        Assert.Equal("Einstellungen", L.Load("de")["Settings"]);
    }
}
