using SkiaSharp;

namespace OddSnap.Mac.Services;

/// <summary>The joined page and what happened to each frame.</summary>
internal sealed record StitchResult(SKBitmap? Image, int FramesUsed, int FramesSkipped, IReadOnlyList<string> Notes, bool Truncated = false);

/// <summary>
/// Joins the frames of a scrolling capture into one tall image. Each frame is matched with the last
/// one that was kept by comparing rows of a small grey sample, with a tolerance, because real frames
/// never match exactly (smooth scrolling, anti-aliasing, fading edges). A strip at the right edge,
/// where scroll bars appear, is ignored. Rows that stay put at the top and bottom between frames
/// (sticky headers and footers) are kept once, from the first and last frame.
/// </summary>
internal static class ScrollStitcher
{
    private const int Samples = 96;
    private const double MatchTolerance = 6.0;
    private const double BandTolerance = 2.0;

    /// <summary>The joined image's size limit, about 480 MB of pixels; a longer page is cut there.</summary>
    public const long MaxOutputPixels = 120_000_000;

    /// <summary>Joins frames already in memory. The caller keeps ownership of them.</summary>
    public static StitchResult Stitch(IReadOnlyList<SKBitmap> frames) =>
        Stitch(frames.Count, i => frames[i], ownsFrames: false);

    /// <summary>
    /// Joins <paramref name="count"/> frames that <paramref name="load"/> reads one at a time (from
    /// disk, in the app), so at most one frame is in memory besides the result. Each frame is read
    /// twice: once to line it up, once to draw it. With <paramref name="ownsFrames"/>, each frame is
    /// disposed as soon as it has been used. The result stops at <paramref name="maxPixels"/>.
    /// </summary>
    public static StitchResult Stitch(int count, Func<int, SKBitmap?> load, bool ownsFrames, long maxPixels = MaxOutputPixels)
    {
        var notes = new List<string>();
        if (count == 0)
            return new StitchResult(null, 0, 0, ["No frames."]);

        // Pass 1: only each frame's row signatures are kept.
        var rows = new List<byte[][]?>(count);
        int width = 0, height = 0;
        var colorType = SKColorType.Unknown;
        var alphaType = SKAlphaType.Unknown;
        for (var i = 0; i < count; i++)
        {
            var frame = load(i);
            try
            {
                if (frame is not null && i == 0)
                    (width, height, colorType, alphaType) = (frame.Width, frame.Height, frame.ColorType, frame.AlphaType);
                rows.Add(frame is not null && frame.Width == width && frame.Height == height ? Signatures(frame) : null);
            }
            finally
            {
                if (ownsFrames)
                    frame?.Dispose();
            }
        }

        if (rows[0] is null)
            return new StitchResult(null, 0, count, ["The first frame could not be read."]);
        if (count == 1)
        {
            var only = load(0);
            return new StitchResult(ownsFrames ? only : only?.Copy(), 1, 0, notes);
        }

        // Sticky bands: what stays in place between the first two frames that differ.
        var (top, bottom) = (0, 0);
        for (var i = 1; i < count; i++)
        {
            if (rows[i] is null)
                continue;
            var bands = FixedBands(rows[0]!, rows[i]!, height);
            if (bands.Top + bands.Bottom < height * 0.8)
            {
                (top, bottom) = bands;
                break;
            }
        }

        // Pieces of the final image: (frame, first row, row count).
        var pieces = new List<(int Frame, int Start, int Count)> { (0, 0, height - bottom) };
        var keptIndex = 0;
        var used = 1;
        var skipped = 0;
        var truncated = false;
        var maxRows = width > 0 ? maxPixels / width : 0;
        var rowsSoFar = (long)(height - bottom);
        for (var i = 1; i < count; i++)
        {
            if (rows[i] is null)
            {
                skipped++;
                notes.Add($"Frame {i + 1} has a different size.");
                continue;
            }

            var shift = FindShift(rows[keptIndex]!, rows[i]!, top, bottom, height);
            if (shift is null)
            {
                skipped++;
                notes.Add($"Frame {i + 1} did not line up with the one before.");
                continue;
            }

            if (shift.Value <= 0)
            {
                skipped++;
                continue;
            }

            if (rowsSoFar + shift.Value + bottom > maxRows)
            {
                truncated = true;
                notes.Add($"Stopped at frame {i + 1}: the joined image reached its size limit.");
                break;
            }

            pieces.Add((i, height - bottom - shift.Value, shift.Value));
            rowsSoFar += shift.Value;
            keptIndex = i;
            used++;
        }

        if (bottom > 0)
            pieces.Add((keptIndex, height - bottom, bottom));

        // Pass 2: draw the pieces, reading each frame once more, in order.
        var total = pieces.Sum(p => p.Count);
        var output = new SKBitmap();
        if (!output.TryAllocPixels(new SKImageInfo(width, total, colorType, alphaType)))
        {
            output.Dispose();
            return new StitchResult(null, used, skipped, [.. notes, "Not enough memory for the joined image."], truncated);
        }

        using (var canvas = new SKCanvas(output))
        {
            var y = 0;
            var loadedIndex = -1;
            SKBitmap? loaded = null;
            try
            {
                foreach (var (frame, start, rowCount) in pieces)
                {
                    if (frame != loadedIndex)
                    {
                        if (ownsFrames)
                            loaded?.Dispose();
                        loaded = load(frame);
                        loadedIndex = frame;
                    }

                    if (loaded is not null)
                        canvas.DrawBitmap(loaded, new SKRect(0, start, width, start + rowCount), new SKRect(0, y, width, y + rowCount));
                    y += rowCount;
                }
            }
            finally
            {
                if (ownsFrames)
                    loaded?.Dispose();
            }
        }

        return new StitchResult(output, used, skipped, notes, truncated);
    }

    /// <summary>
    /// How far frame b scrolled past frame a, in rows: b's row r shows what a's row r + shift showed.
    /// Null when nothing lines up well enough, or the overlap is blank so the shift cannot be told.
    /// </summary>
    internal static int? FindShift(byte[][] a, byte[][] b, int top, int bottom, int height)
    {
        var bodyEnd = height - bottom;
        var body = bodyEnd - top;
        if (body < 8)
            return null;
        var minOverlap = Math.Max(4, body / 8);
        int? best = null;
        var bestScore = double.MaxValue;
        for (var shift = 1; shift <= body - minOverlap; shift++)
        {
            double total = 0;
            var count = 0;
            for (var r = top; r + shift < bodyEnd; r += 2)
            {
                total += Difference(a[r + shift], b[r]);
                count++;
                // Stop early once this shift cannot beat the best one.
                if (count >= 8 && total / count > bestScore * 1.5 + 4)
                    break;
            }

            if (count == 0)
                continue;
            var score = total / count;
            if (score < bestScore)
            {
                bestScore = score;
                best = shift;
            }
        }

        if (best is null || bestScore > MatchTolerance)
            return null;
        // A blank overlap (one repeated row) matches any shift.
        if (IsBlank(b, top, bodyEnd - best.Value))
            return null;
        return best;
    }

    /// <summary>Rows at the top and bottom that are the same in both frames (sticky header and footer).</summary>
    internal static (int Top, int Bottom) FixedBands(byte[][] a, byte[][] b, int height)
    {
        var cap = (int)(height * 0.4);
        var top = 0;
        while (top < cap && Difference(a[top], b[top]) < BandTolerance)
            top++;
        var bottom = 0;
        while (bottom < cap && Difference(a[height - 1 - bottom], b[height - 1 - bottom]) < BandTolerance)
            bottom++;
        // A band that is just a uniform edge carries nothing worth keeping fixed.
        if (top > 0 && IsBlank(a, 0, top))
            top = 0;
        if (bottom > 0 && IsBlank(a, height - bottom, height))
            bottom = 0;
        return (top, bottom);
    }

    /// <summary>One grey sample row per image row, leaving out the right-edge strip.</summary>
    internal static byte[][] Signatures(SKBitmap bitmap)
    {
        var usable = Math.Max(1, bitmap.Width - Math.Max(16, bitmap.Width / 25));
        var result = new byte[bitmap.Height][];
        for (var y = 0; y < bitmap.Height; y++)
        {
            var row = new byte[Samples];
            for (var i = 0; i < Samples; i++)
            {
                var x = (int)((i + 0.5) * usable / Samples);
                var c = bitmap.GetPixel(x, y);
                row[i] = (byte)((c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000);
            }

            result[y] = row;
        }

        return result;
    }

    internal static double Difference(byte[] a, byte[] b)
    {
        var total = 0;
        for (var i = 0; i < a.Length; i++)
            total += Math.Abs(a[i] - b[i]);
        return (double)total / a.Length;
    }

    private static bool IsBlank(byte[][] rows, int start, int end)
    {
        if (end - start < 2)
            return true;
        var first = rows[start];
        for (var r = start + 1; r < end; r++)
        {
            if (Difference(first, rows[r]) > 1.5)
                return false;
            var spread = rows[r].Max() - rows[r].Min();
            if (spread > 12)
                return false;
        }

        return true;
    }
}
