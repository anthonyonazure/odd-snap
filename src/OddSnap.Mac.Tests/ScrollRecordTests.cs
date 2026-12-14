using System.Text.Json;
using OddSnap.Mac.Services;
using SkiaSharp;
using Xunit;

namespace OddSnap.Mac.Tests;

/// <summary>The written record of each scrolling capture, and the one-screen check it feeds.</summary>
public sealed class ScrollRecordTests
{
    private static JsonElement Json(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    [Fact]
    public void RecordGroupsAlikeStepsAndSaysWhatEachDid()
    {
        var root = Json("""
            {"status":"ok","stoppedBy":"end","steps":[
              {"n":1,"kind":"gesture","down":true,"asked":1213,"moved":1180,"result":"moved"},
              {"n":2,"kind":"gesture","down":true,"asked":1213,"moved":1213,"result":"moved"},
              {"n":3,"kind":"gesture","down":true,"asked":1213,"moved":170,"result":"moved"},
              {"n":4,"kind":"gesture","down":true,"asked":1213,"moved":6,"result":"nudged"},
              {"n":5,"kind":"gesture","down":true,"asked":1213,"moved":0,"result":"ignored"},
              {"n":6,"kind":"precise","down":true,"asked":1213,"moved":-4,"result":"bounced"},
              {"n":7,"kind":"lines","down":false,"asked":1213,"result":"unclear"}
            ]}
            """);

        var steps = ScrollRecord.Parse(root);
        Assert.Equal(7, steps.Count);
        Assert.Null(steps[6].Moved);
        Assert.False(steps[6].Down);
        Assert.Equal(
            "1-3 swipe down 1213 pt: moved 170 to 1213; 4 swipe down 1213 pt: nudged 6; 5 swipe down 1213 pt: nothing changed; " +
            "6 plain steps down 1213 pt: bounced -4; 7 wheel up 1213 pt: changed, distance unclear",
            ScrollRecord.Describe(steps));
    }

    [Fact]
    public void RecordOfTheMacBookProFailureReadsPlainly()
    {
        // What the 14 December capture would have written: one nudge, then swipes that did nothing.
        var root = Json("""
            {"steps":[
              {"n":1,"kind":"gesture","down":true,"asked":1213,"moved":5,"result":"nudged"},
              {"n":2,"kind":"gesture","down":true,"asked":1213,"moved":0,"result":"ignored"},
              {"n":3,"kind":"gesture","down":false,"asked":1213,"moved":0,"result":"ignored"}
            ]}
            """);

        Assert.Equal("1 swipe down 1213 pt: nudged 5; 2 swipe down 1213 pt: nothing changed; 3 swipe up 1213 pt: nothing changed",
            ScrollRecord.Describe(ScrollRecord.Parse(root)));
    }

    [Fact]
    public void RecordSaysWhenThePointerMovedToTheMiddle()
    {
        // The pointer started beside a panel that scrolls: nothing moved, so it moved to the middle.
        var root = Json("""
            {"steps":[
              {"n":1,"kind":"precise","down":true,"asked":506,"moved":0,"result":"bounced"},
              {"n":2,"kind":"precise","down":true,"asked":1213,"result":"ignored"},
              {"n":3,"kind":"pointer","down":true,"asked":0,"result":"moved-pointer"},
              {"n":4,"kind":"precise","down":true,"asked":506,"moved":506,"result":"moved"}
            ]}
            """);

        Assert.Equal("1 plain steps down 506 pt: bounced 0; 2 plain steps down 1213 pt: nothing changed; " +
            "3: little moved, so the pointer moved to the middle and the capture started again; 4 plain steps down 506 pt: moved 506",
            ScrollRecord.Describe(ScrollRecord.Parse(root)));
    }

    [Fact]
    public void MissingOrOddStepsDoNotBreakTheRecord()
    {
        Assert.Empty(ScrollRecord.Parse(Json("""{"status":"ok"}""")));
        Assert.Empty(ScrollRecord.Parse(Json("""{"steps":"none"}""")));
        Assert.Equal("no steps", ScrollRecord.Describe([]));
        var odd = ScrollRecord.Parse(Json("""{"steps":[{"kind":7},3,{"n":2}]}"""));
        Assert.Equal(2, odd.Count);
        Assert.Equal("?", odd[0].Kind);
    }

    [Fact]
    public void ExpectedShiftsReadFromTheHelper()
    {
        var shifts = ScrollRecord.ExpectedShifts(Json("""{"shifts":[null,1274,1274,"x",352]}"""));
        Assert.Equal([null, 1274, 1274, null, 352], shifts);
        Assert.Empty(ScrollRecord.ExpectedShifts(Json("""{"status":"ok"}""")));
    }

    /// <summary>
    /// A page of rows that all look alike (the same shape, only a small mark differs, as numbered rows
    /// of a list do), and frames scrolled through it by <paramref name="step"/> rows.
    /// </summary>
    private static (SKBitmap Page, List<SKBitmap> Frames) LookAlikePage(int rowHeight, int rows, int frameHeight, int step, int noiseLevel)
    {
        var page = new SKBitmap(200, rowHeight * rows);
        for (var y = 0; y < page.Height; y++)
        {
            var row = y / rowHeight;
            var inRow = y % rowHeight;
            for (var x = 0; x < page.Width; x++)
            {
                var shade = (byte)(row % 2 == 0 ? 250 : 238);
                // Every row: the same dark label block and bar. A one pixel mark that moves along the row is
                // the only difference, finer than the matching samples, as the digits of a row number are.
                var label = inRow > 6 && inRow < rowHeight - 6 && x > 8 && x < 40;
                var bar = inRow > 9 && inRow < rowHeight - 9 && x > 50 && x < 140;
                var mark = inRow > 4 && inRow < rowHeight - 4 && x == 150 + row % 40;
                page.SetPixel(x, y, label || mark ? new SKColor(30, 30, 30) : bar ? new SKColor(60, 100, 160) : new SKColor(shade, shade, shade));
            }
        }

        // Real frames never match exactly (anti-aliasing, a fading scroll bar), so each gets a little noise.
        var noise = new Random(5);
        var frames = new List<SKBitmap>();
        for (var top = 0; top + frameHeight <= page.Height; top += step)
        {
            var frame = new SKBitmap(200, frameHeight);
            for (var y = 0; y < frameHeight; y++)
            {
                for (var x = 0; x < 200; x++)
                {
                    var c = page.GetPixel(x, top + y);
                    var d = noise.Next(-noiseLevel, noiseLevel + 1);
                    frame.SetPixel(x, y, new SKColor((byte)Math.Clamp(c.Red + d, 0, 255), (byte)Math.Clamp(c.Green + d, 0, 255), (byte)Math.Clamp(c.Blue + d, 0, 255)));
                }
            }

            frames.Add(frame);
        }

        return (page, frames);
    }

    [Fact]
    public void LookAlikeRowsJoinAtTheDistanceTheScrollingExpects()
    {
        var (page, frames) = LookAlikePage(rowHeight: 30, rows: 60, frameHeight: 300, step: 213, noiseLevel: 6);
        var expected = frames.Select((_, i) => i == 0 ? (int?)null : 213).ToList();
        var result = ScrollStitcher.Stitch(frames, expected);

        var joinedHeight = 300 + 213 * (frames.Count - 1);
        Assert.Equal(frames.Count, result.FramesUsed);
        Assert.Equal(joinedHeight, result.Image!.Height);
        for (var y = 0; y < joinedHeight; y += 3)
        {
            for (var x = 0; x < 180; x += 3)
                Assert.True(Math.Abs(page.GetPixel(x, y).Red - result.Image.GetPixel(x, y).Red) <= 6, $"row {y} column {x} differs from the page");
        }
        result.Image.Dispose();
        page.Dispose();
        frames.ForEach(f => f.Dispose());
    }

    [Fact]
    public void AWrongExpectationFallsBackToSearchingEverywhere()
    {
        // Frames moved 170 rows each, but the scrolling expected 120 (a swipe that went further).
        var page = new SKBitmap(160, 1000);
        var random = new Random(9);
        for (var y = 0; y < page.Height; y++)
        {
            var seed = random.Next(256);
            for (var x = 0; x < page.Width; x++)
                page.SetPixel(x, y, new SKColor((byte)((seed + x * 7) % 256), (byte)((seed * 3 + y) % 256), (byte)(seed ^ x)));
        }

        var frames = new List<SKBitmap>();
        for (var top = 0; top + 300 <= page.Height; top += 170)
        {
            var frame = new SKBitmap(160, 300);
            using var canvas = new SKCanvas(frame);
            canvas.DrawBitmap(page, new SKRect(0, top, 160, top + 300), new SKRect(0, 0, 160, 300));
            frames.Add(frame);
        }

        var result = ScrollStitcher.Stitch(frames, frames.Select((_, i) => i == 0 ? (int?)null : 120).ToList());
        Assert.Equal(frames.Count, result.FramesUsed);
        Assert.Equal(300 + 170 * (frames.Count - 1), result.Image!.Height);
        result.Image.Dispose();
        page.Dispose();
        frames.ForEach(f => f.Dispose());
    }

    [Fact]
    public void AFrameTheScrollingMovedThatCannotBeLinedUpIsReported()
    {
        // The scrolling says the second frame moved 100 rows, but it shows the same view: it cannot be
        // joined, and the result says part of the page may be missing instead of dropping it silently.
        using var a = new SKBitmap(120, 200);
        var random = new Random(2);
        for (var y = 0; y < 200; y++)
        {
            var shade = (byte)random.Next(256);
            for (var x = 0; x < 120; x++)
                a.SetPixel(x, y, new SKColor(shade, (byte)(x * 2), (byte)(shade ^ x)));
        }

        using var b = a.Copy();
        var result = ScrollStitcher.Stitch([a, b], [null, 100]);
        Assert.Equal(1, result.FramesLost);
        result.Image?.Dispose();
    }

    [Fact]
    public void JoiningSaysHowMuchScrollingAdded()
    {
        static SKBitmap Frame(int seed)
        {
            var frame = new SKBitmap(120, 200);
            var random = new Random(seed);
            for (var y = 0; y < frame.Height; y++)
            {
                var shade = (byte)random.Next(256);
                for (var x = 0; x < frame.Width; x++)
                    frame.SetPixel(x, y, new SKColor(shade, (byte)((x * 5 + y) % 256), (byte)(shade ^ x)));
            }

            return frame;
        }

        // A page of 200 + 9 rows: the second frame is the first moved up 9 rows.
        using var page = new SKBitmap(120, 209);
        using (var first = Frame(3))
        using (var canvas = new SKCanvas(page))
        {
            canvas.DrawBitmap(first, 0, 0);
            using var tail = Frame(4);
            canvas.DrawBitmap(tail, new SKRect(0, 0, 120, 9), new SKRect(0, 200, 120, 209));
        }

        using var a = new SKBitmap(120, 200);
        using var b = new SKBitmap(120, 200);
        using (var ca = new SKCanvas(a)) ca.DrawBitmap(page, new SKRect(0, 0, 120, 200), new SKRect(0, 0, 120, 200));
        using (var cb = new SKCanvas(b)) cb.DrawBitmap(page, new SKRect(0, 9, 120, 209), new SKRect(0, 0, 120, 200));

        var result = ScrollStitcher.Stitch([a, b]);
        Assert.Equal(200, result.FrameHeight);
        Assert.Equal(result.Image!.Height - 200, result.ExtraRows);
        // Less than a fifth of a screen: OddSnap tells the person it barely scrolled.
        Assert.True(result.ExtraRows * 5 < result.FrameHeight);
        result.Image.Dispose();
    }
}
