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
