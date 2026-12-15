using SkiaSharp;

namespace OddSnap.Mac.Services;

/// <summary>The joined page and what happened to each frame.</summary>
internal sealed record StitchResult(SKBitmap? Image, int FramesUsed, int FramesSkipped, IReadOnlyList<string> Notes, bool Truncated = false)
{
    /// <summary>Frames that changed but could not be matched to the page (not the same view again).</summary>
    public int FramesUnmatched { get; init; }

    /// <summary>The window changed, yet no frame after the first could be matched to it: the result is one screen.</summary>
    public bool NothingJoined => FramesUsed == 1 && FramesUnmatched > 0;

    /// <summary>
    /// Frames stopped lining up part way down, before the end of the page was reached, so the result
    /// ends there. (Frames past the end that don't line up, while something plays, lose nothing.)
    /// </summary>
    public bool StoppedEarly { get; init; }

    /// <summary>
    /// The columns that scrolled, in frame pixels, when still parts stood beside them (side columns
    /// that stay put, as on X); null when the whole width scrolled.
    /// </summary>
    public (int Left, int Right)? MovingPart { get; init; }

    /// <summary>The height of one frame, in pixels.</summary>
    public int FrameHeight { get; init; }

    /// <summary>How many rows the joined page has below the first frame: what scrolling added.</summary>
    public int ExtraRows { get; init; }

    /// <summary>Frames the scrolling says moved the page down that could not be lined up: part of the page may be missing.</summary>
    public int FramesLost { get; init; }
}

/// <summary>
/// Joins the frames of a scrolling capture into one tall image. Each frame is matched with the last
/// one that was kept by comparing rows of a small grey sample, with a tolerance, because real frames
/// never match exactly (smooth scrolling, anti-aliasing, fading edges). A strip at the right edge,
/// where scroll bars appear, is ignored. Rows that stay put at the top and bottom between frames
/// (sticky headers and footers) are kept once, from the first and last frame.
/// Pages often scroll only in the middle: side columns stay put (X keeps its menu and its right
/// column still) and videos keep playing. Only the columns that move take part in the matching, a
/// playing video counts as a few rows that don't match, and below the first frame only the moving
/// part is drawn, on the page's background, the way the full page would look.
/// </summary>
internal static class ScrollStitcher
{
    private const int Samples = 96;
    private const double MatchTolerance = 6.0;
    private const double BandTolerance = 2.0;

    /// <summary>A column that changes less than this between two frames, in place, did not move.</summary>
    private const double StillColumnTolerance = 1.0;

    /// <summary>Row differences are capped at this when scoring a shift, so a playing video cannot outweigh the rows that match.</summary>
    private const double ScoreCap = 24.0;

    /// <summary>At the chosen shift, at least this share of the rows that show something must match.</summary>
    private const double MinMatchedShare = 0.5;

    /// <summary>An unsure shift needs at least this many matching rows (compared every other row).</summary>
    private const int MinUnsureRows = 12;

    /// <summary>Shifts closer than this to the best one are its neighbours, not rivals.</summary>
    private const int NearShift = 8;

    /// <summary>An unsure shift must score at least this much better than any rival.</summary>
    private const double ClearMargin = 2.0;

    /// <summary>A grey sample row whose values spread less than this shows nothing (plain background).</summary>
    private const int PlainSpread = 12;

    /// <summary>The joined image's size limit, about 480 MB of pixels; a longer page is cut there.</summary>
    public const long MaxOutputPixels = 120_000_000;

    /// <summary>Joins frames already in memory. The caller keeps ownership of them.</summary>
    public static StitchResult Stitch(IReadOnlyList<SKBitmap> frames, IReadOnlyList<int?>? expected = null) =>
        Stitch(frames.Count, i => frames[i], ownsFrames: false, expected: expected);

    /// <summary>
    /// Joins <paramref name="count"/> frames that <paramref name="load"/> reads one at a time (from
    /// disk, in the app), so at most one frame is in memory besides the result. Each frame is read
    /// twice: once to line it up, once to draw it. With <paramref name="ownsFrames"/>, each frame is
    /// disposed as soon as it has been used. The result stops at <paramref name="maxPixels"/>.
    /// <paramref name="expected"/> gives, for each frame, how far the scrolling expects it to have moved
    /// past the frame before, in pixels (null where unknown): the scrolling measured it, or asked for
    /// exactly that much. A frame is first lined up near that distance; on pages of look-alike rows a
    /// few rows' shift otherwise lines up as well as the true one.
    /// </summary>
    public static StitchResult Stitch(int count, Func<int, SKBitmap?> load, bool ownsFrames, long maxPixels = MaxOutputPixels, IReadOnlyList<int?>? expected = null)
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
        var unmatched = 0;
        var lost = 0;
        var truncated = false;
        var maxRows = width > 0 ? maxPixels / width : 0;
        var rowsSoFar = (long)(height - bottom);
        var votes = new int[Samples];

        // A first look at each frame against the one before. Every scroll step is about the same size,
        // so the usual step settles a match that a playing video made unsure.
        var nextTo = new Alignment?[count];
        for (var i = 1; i < count; i++)
        {
            if (rows[i - 1] is not null && rows[i] is not null)
                nextTo[i] = Align(rows[i - 1]!, rows[i]!, top, bottom, height);
        }

        var usual = UsualStep(nextTo, height);
        var ended = false;
        var unmatchedSinceJoin = false;
        for (var i = 1; i < count; i++)
        {
            if (rows[i] is null)
            {
                skipped++;
                notes.Add($"Frame {i + 1} has a different size.");
                continue;
            }

            // Near the distance the scrolling expects first; a sure match there settles it.
            var hint = ExpectedShift(expected, keptIndex, i);
            Alignment? guided = null;
            if (hint is { } forward && forward > 0)
            {
                var near = NearExpected(height);
                guided = AlignWithin(rows[keptIndex]!, rows[i]!, top, bottom, height, forward - near, forward + near);
                // The last step of a page moves less than asked, but the scrolling still went forward.
                if (guided is not { Shift: > 0 })
                    guided = AlignWithin(rows[keptIndex]!, rows[i]!, top, bottom, height, 1, forward + near);
            }

            // The usual step only says something about a frame and the one just before it.
            var alignment = guided is { Shift: > 0, Sure: true } sureGuided
                ? sureGuided
                : keptIndex == i - 1
                ? nextTo[i] is { Shift: not null, Sure: true } next ? next : Align(rows[keptIndex]!, rows[i]!, top, bottom, height, usual)
                : Align(rows[keptIndex]!, rows[i]!, top, bottom, height);
            if (hint is > 0 && alignment.Shift is not > 0)
                lost++;
            if (alignment.Shift is null)
            {
                skipped++;
                unmatched++;
                unmatchedSinceJoin = true;
                notes.Add($"Frame {i + 1} did not line up with the one before.");
                continue;
            }

            if (alignment.Shift.Value <= 0)
            {
                skipped++;
                continue;
            }

            // A step much shorter than usual reaches the end of the page. Past it, scrolling only makes
            // the page bounce (elastic overscroll), which looks like tiny steps; those add nothing.
            // A full step again (a feed that loaded more) still counts.
            // A step the scrolling reported (a short probe, or the measured last bit) is never taken for one.
            var shortStep = guided is not { Shift: > 0, Sure: true } && usual is { } full && alignment.Shift.Value * 2 < full;
            if (shortStep && ended)
            {
                skipped++;
                continue;
            }

            ended |= shortStep;
            if (rowsSoFar + alignment.Shift.Value + bottom > maxRows)
            {
                truncated = true;
                notes.Add($"Stopped at frame {i + 1}: the joined image reached its size limit.");
                break;
            }

            for (var c = 0; c < Samples; c++)
            {
                if (alignment.PageColumns![c])
                    votes[c]++;
            }
            pieces.Add((i, height - bottom - alignment.Shift.Value, alignment.Shift.Value));
            rowsSoFar += alignment.Shift.Value;
            keptIndex = i;
            used++;
            unmatchedSinceJoin = false;
        }

        if (bottom > 0)
            pieces.Add((keptIndex, height - bottom, bottom));
        // The moving part: columns that moved with the page in at least a third of the joined steps,
        // so one odd step (side columns nudged a pixel at the very end) cannot widen it.
        var part = MovingSpan(votes.Select(v => v > 0 && v * 3 >= used - 1).ToArray(), width, rows[0]!);

        // Pass 2: draw the pieces, reading each frame once more, in order.
        var total = pieces.Sum(p => p.Count);
        var output = new SKBitmap();
        if (!output.TryAllocPixels(new SKImageInfo(width, total, colorType, alphaType)))
        {
            output.Dispose();
            return new StitchResult(null, used, skipped, [.. notes, "Not enough memory for the joined image."], truncated) { FramesUnmatched = unmatched };
        }

        using (var canvas = new SKCanvas(output))
        using (var background = new SKPaint())
        {
            var y = 0;
            var loadedIndex = -1;
            SKBitmap? loaded = null;
            try
            {
                for (var p = 0; p < pieces.Count; p++)
                {
                    var (frame, start, rowCount) = pieces[p];
                    if (frame != loadedIndex)
                    {
                        if (ownsFrames)
                            loaded?.Dispose();
                        loaded = load(frame);
                        loadedIndex = frame;
                        if (p == 0 && part is not null && loaded is not null)
                            background.Color = BackgroundOutside(loaded, part.Value);
                    }

                    if (loaded is not null)
                    {
                        if (p == 0 || part is null)
                        {
                            canvas.DrawBitmap(loaded, new SKRect(0, start, width, start + rowCount), new SKRect(0, y, width, y + rowCount));
                        }
                        else
                        {
                            // Below the first frame only the moving part continues; still side columns
                            // would repeat, so their place shows the page's background instead.
                            var (left, right) = part.Value;
                            canvas.DrawRect(new SKRect(0, y, width, y + rowCount), background);
                            canvas.DrawBitmap(loaded, new SKRect(left, start, right, start + rowCount), new SKRect(left, y, right, y + rowCount));
                        }
                    }

                    y += rowCount;
                }
            }
            finally
            {
                if (ownsFrames)
                    loaded?.Dispose();
            }
        }

        return new StitchResult(output, used, skipped, notes, truncated)
        {
            FramesUnmatched = unmatched,
            MovingPart = part,
            StoppedEarly = used > 1 && unmatchedSinceJoin && !ended && !truncated,
            FrameHeight = height,
            ExtraRows = total - height,
            FramesLost = lost,
        };
    }

    /// <summary>How frame b lines up with frame a: the shift, and which sample columns moved with the page.</summary>
    /// <param name="Shift">b's row r shows what a's row r + shift showed; 0 when nothing moved; null when nothing lines up.</param>
    /// <param name="PageColumns">The sample columns that moved by that shift (the scrolling part), when the shift is above 0.</param>
    /// <param name="Sure">
    /// Most rows that show something match. When false, fewer do (a video filled much of the overlap)
    /// but the shift still beats every other clearly; such a shift is used only when it agrees with the usual step.
    /// </param>
    internal readonly record struct Alignment(int? Shift, bool[]? PageColumns, bool Sure = true);

    /// <summary>
    /// The usual scroll step: the middle of the sure steps, when at least two of them agree with it.
    /// Every step scrolls the same distance except the last, so it settles frames a video left unclear.
    /// Only steps of a fifth of the frame or more count: OddSnap scrolls about 70% of the view each
    /// time, and the tiny shifts of a page bouncing at its end are not scroll steps.
    /// </summary>
    private static int? UsualStep(IEnumerable<Alignment?> alignments, int height)
    {
        var near = NearUsual(height);
        var sure = alignments.Where(a => a is { Sure: true, Shift: > 0 } && a.Value.Shift * 5 >= height).Select(a => a!.Value.Shift!.Value).Order().ToList();
        if (sure.Count < 2)
            return null;
        var middle = sure[sure.Count / 2];
        return sure.Count(s => Math.Abs(s - middle) <= near) >= 2 ? middle : null;
    }

    /// <summary>How close a shift must be to the usual step to count as the same step.</summary>
    private static int NearUsual(int height) => Math.Max(4, height / 100);

    /// <summary>How far from the expected distance a frame is looked for first.</summary>
    private static int NearExpected(int height) => Math.Max(NearShift, height / 50);

    /// <summary>The expected distance from frame <paramref name="from"/> to frame <paramref name="to"/>: the sum of the steps between, when all are known.</summary>
    private static int? ExpectedShift(IReadOnlyList<int?>? expected, int from, int to)
    {
        if (expected is null || to >= expected.Count)
            return null;
        var total = 0;
        for (var k = from + 1; k <= to; k++)
        {
            if (expected[k] is not { } step)
                return null;
            total += step;
        }

        return total;
    }

    /// <summary>
    /// How far frame b scrolled past frame a, in rows: b's row r shows what a's row r + shift showed.
    /// Null when nothing lines up well enough, or the overlap is blank so the shift cannot be told;
    /// 0 when nothing in the frame moved.
    /// </summary>
    internal static int? FindShift(byte[][] a, byte[][] b, int top, int bottom, int height) =>
        Align(a, b, top, bottom, height, null).Shift;

    /// <summary>
    /// Lines frame b up with frame a. Columns that are the same in both, in place, are left out (side
    /// columns that stay put, plain background); each candidate shift is scored on the rest, with row
    /// differences capped so a playing video weighs no more than a few unmatched rows. When no shift
    /// explains b better than staying put (only a video changed), nothing moved. At the best shift,
    /// the columns whose typical row matches are the moving part. The shift is sure when at least half
    /// of the rows that show something there match, or when many do and no shift elsewhere comes
    /// close; unsure when only a few do but still no shift elsewhere comes close.
    /// </summary>
    internal static Alignment Align(byte[][] a, byte[][] b, int top, int bottom, int height, int? usual = null)
    {
        var bodyEnd = height - bottom;
        var body = bodyEnd - top;
        if (body < 8 || IsBlank(b, top, bodyEnd))
            return new Alignment(null, null);

        var columns = Enumerable.Range(0, Samples).Where(c => ColumnChange(a, b, c, 0, top, bodyEnd) > StillColumnTolerance).ToArray();
        if (columns.Length == 0)
            return new Alignment(0, null);

        // Rows that show something in the changed columns. Plain rows (background) match each other
        // at any shift, so they say nothing about the shift and are left out of every score.
        var showsA = a.Select(row => Spread(row, columns) > PlainSpread).ToArray();
        var showsB = b.Select(row => Spread(row, columns) > PlainSpread).ToArray();

        var minOverlap = Math.Max(4, body / 8);
        var scores = new double[body - minOverlap + 1];
        Array.Fill(scores, double.MaxValue);
        int? best = null;
        var bestScore = double.MaxValue;
        for (var shift = 1; shift <= body - minOverlap; shift++)
        {
            // Every other row of the overlap, visited in a spread-out order so the first few already
            // cover the whole overlap (a video at its top cannot end a good shift early).
            var n = (bodyEnd - shift - top + 1) / 2;
            if (n == 0)
                continue;
            var stride = SpreadStride(n);
            double total = 0;
            var count = 0;
            for (var k = 0; k < n; k++)
            {
                var r = top + 2 * (int)((long)k * stride % n);
                if (!showsA[r + shift] && !showsB[r])
                    continue;
                total += Math.Min(ScoreCap, Difference(a[r + shift], b[r], columns));
                count++;
                // Stop early once this shift cannot beat the best one, or nothing matches at all.
                if (count >= 12 && (total / count > bestScore * 1.5 + 4 || (count >= 24 && total / count > ScoreCap * 0.85)))
                    break;
            }

            if (count < 4)
                continue;
            var score = total / count;
            scores[shift] = score;
            if (score < bestScore)
            {
                bestScore = score;
                best = shift;
            }
        }

        // The view can also move back: a page that bounced at its end springs back. That is not a
        // step down the page, and it must not be taken for one.
        var back = 0;
        var backScore = double.MaxValue;
        for (var shift = 1; shift <= body / 3; shift++)
        {
            var n = (bodyEnd - shift - top + 1) / 2;
            if (n == 0)
                continue;
            var stride = SpreadStride(n);
            double total = 0;
            var count = 0;
            for (var k = 0; k < n; k++)
            {
                var r = top + shift + 2 * (int)((long)k * stride % n);
                if (r >= bodyEnd || (!showsA[r - shift] && !showsB[r]))
                    continue;
                total += Math.Min(ScoreCap, Difference(a[r - shift], b[r], columns));
                count++;
                if (count >= 12 && (total / count > Math.Min(bestScore, backScore) * 1.5 + 4 || (count >= 24 && total / count > ScoreCap * 0.85)))
                    break;
            }

            if (count >= 4 && total / count < backScore)
                (back, backScore) = (shift, total / count);
        }

        if (best is null)
            return new Alignment(null, null);
        var s = best.Value;

        // Staying put explains b at least as well, and plenty of rows are unchanged in place: only
        // something playing in place (a video) changed. A frame of something else entirely matches
        // nowhere, in place included, so it is not taken for a still view. The whole frame counts here:
        // rows unchanged above and below a video look like sticky bands and are not in the body.
        double stillTotal = 0;
        var stillCount = 0;
        var stillMatched = 0;
        for (var r = 0; r < height; r += 2)
        {
            if (!showsA[r] && !showsB[r])
                continue;
            var difference = Difference(a[r], b[r], columns);
            stillTotal += Math.Min(ScoreCap, difference);
            stillCount++;
            if (difference <= MatchTolerance)
                stillMatched++;
        }

        if (stillCount > 0 && stillTotal / stillCount <= Math.Min(bestScore, backScore))
            return stillMatched >= MinUnsureRows ? new Alignment(0, null) : new Alignment(null, null);
        // A spring back matches nearly every row that shows something; a video-filled overlap can
        // merely score better backwards without that.
        var movedBack = back > 0 && backScore < bestScore && MatchedShare(a, b, columns, -back, top, bodyEnd) >= MinMatchedShare;
        if (movedBack)
            return new Alignment(-back, null);

        // The moving part: the changed columns whose typical row matches at this shift. When a video
        // fills most of the overlap, few columns qualify, so the rows are then judged on all changed ones.
        var page = new bool[Samples];
        var pageColumns = columns.Where(c => MedianChange(a, b, c, s, top, bodyEnd) <= MatchTolerance
            && ColumnChange(a, b, c, s, top, bodyEnd) < ColumnChange(a, b, c, 0, top, bodyEnd)).ToArray();
        foreach (var c in pageColumns)
            page[c] = true;
        var judged = pageColumns.Length >= Math.Min(4, columns.Length) ? pageColumns : columns;

        // Of the rows that show something in the moving part, how many match.
        var shown = 0;
        var matched = 0;
        for (var r = top; r + s < bodyEnd; r += 2)
        {
            if (Spread(a[r + s], judged) <= PlainSpread && Spread(b[r], judged) <= PlainSpread)
                continue;
            shown++;
            if (Difference(a[r + s], b[r], judged) <= MatchTolerance)
                matched++;
        }

        // A blank overlap (nothing shown) matches any shift, so it says nothing either way.
        var blank = shown < 4;
        if (!blank && matched >= shown * MinMatchedShare)
            return new Alignment(s, page);

        // Otherwise the best score elsewhere (away from this shift) must be clearly worse. Then many
        // matching rows (a tenth of the frame, compared every other row) are sure on their own; a few
        // are enough only when the shift agrees with the usual step.
        var elsewhere = double.MaxValue;
        for (var shift = 1; shift < scores.Length; shift++)
        {
            if (Math.Abs(shift - s) > NearShift)
                elsewhere = Math.Min(elsewhere, scores[shift]);
        }

        var clear = !blank && elsewhere >= bestScore + ClearMargin;
        var near = NearUsual(height);
        if (clear && matched >= MinUnsureRows)
        {
            if (matched * 2 >= body / 10)
                return new Alignment(s, page);
            // A few matching rows are enough only when the shift agrees with the usual step.
            if (usual is { } step && Math.Abs(s - step) <= near)
                return new Alignment(s, page, Sure: false);
        }

        // Nothing clear: a video or plain background filled the overlap, so no shift can be told from
        // it. The frame changed, so it moved; unless a shift elsewhere clearly beats it, it moved
        // exactly the usual step (the scrolling itself is the same each time).
        if (usual is not { } usualStep || usualStep > body - minOverlap || (clear && Math.Abs(s - usualStep) > near) || movedBack)
            return new Alignment(null, null);
        return !clear || Score(a, b, columns, usualStep, top, bodyEnd) <= bestScore + ClearMargin
            ? new Alignment(usualStep, new bool[Samples], Sure: false)
            : new Alignment(null, null);
    }

    /// <summary>
    /// Lines frame b up with frame a between <paramref name="low"/> and <paramref name="high"/> rows, around
    /// the distance the scrolling measured or sent: the best shift there, taken only when most rows that
    /// show something line up. The scrolling knows the page moved forward, so a spring back or a still
    /// view, which pages of look-alike rows can fake, is not considered.
    /// </summary>
    internal static Alignment AlignWithin(byte[][] a, byte[][] b, int top, int bottom, int height, int low, int high)
    {
        var bodyEnd = height - bottom;
        var body = bodyEnd - top;
        if (body < 8 || IsBlank(b, top, bodyEnd))
            return new Alignment(null, null);
        var columns = Enumerable.Range(0, Samples).Where(c => ColumnChange(a, b, c, 0, top, bodyEnd) > StillColumnTolerance).ToArray();
        if (columns.Length == 0)
            return new Alignment(null, null);

        var minOverlap = Math.Max(4, body / 8);
        int? best = null;
        var bestScore = double.MaxValue;
        for (var shift = Math.Max(1, low); shift <= Math.Min(high, body - minOverlap); shift++)
        {
            var score = Score(a, b, columns, shift, top, bodyEnd);
            if (score < bestScore)
                (best, bestScore) = (shift, score);
        }

        if (best is not { } s)
            return new Alignment(null, null);
        // As when searching everywhere, rows are judged on the columns that move with the page (a fixed
        // badge in a corner changes too, without moving); at least a third of the changed ones must.
        var pageColumns = columns.Where(c => MedianChange(a, b, c, s, top, bodyEnd) <= MatchTolerance
            && ColumnChange(a, b, c, s, top, bodyEnd) < ColumnChange(a, b, c, 0, top, bodyEnd)).ToArray();
        if (pageColumns.Length < Math.Max(4, columns.Length / 3) || MatchedShare(a, b, pageColumns, s, top, bodyEnd) < MinMatchedShare)
            return new Alignment(null, null);
        var page = new bool[Samples];
        foreach (var c in pageColumns)
            page[c] = true;
        return new Alignment(s, page);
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
        var result = new byte[bitmap.Height][];
        var xs = Enumerable.Range(0, Samples).Select(i => SampleX(i, bitmap.Width)).ToArray();
        for (var y = 0; y < bitmap.Height; y++)
        {
            var row = new byte[Samples];
            for (var i = 0; i < Samples; i++)
            {
                var c = bitmap.GetPixel(xs[i], y);
                row[i] = (byte)((c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000);
            }

            result[y] = row;
        }

        return result;
    }

    /// <summary>The width the samples spread over: all but the right-edge strip where scroll bars appear.</summary>
    private static int Usable(int width) => Math.Max(1, width - Math.Max(16, width / 25));

    private static int SampleX(int i, int width) => (int)((i + 0.5) * Usable(width) / Samples);

    /// <summary>
    /// The pixel columns the moving sample columns cover, widened over up to three mostly plain
    /// columns on each side (background, or the moving part's own border line), so the border comes
    /// along without repeating anything beside it. Null when that is most of the width.
    /// </summary>
    internal static (int Left, int Right)? MovingSpan(bool[] moving, int width, byte[][] first)
    {
        var start = Array.IndexOf(moving, true);
        var end = Array.LastIndexOf(moving, true);
        if (start < 0)
            return null;
        // Mostly plain: at least 95% of its rows are one shade (a border line, or background crossed
        // only by the thin lines between posts). A column with text or buttons beside the feed is not.
        bool Plain(int column)
        {
            var shades = new int[256];
            foreach (var row in first)
                shades[row[column]]++;
            var best = 0;
            for (var v = 0; v < 256; v++)
            {
                var near = 0;
                for (var d = Math.Max(0, v - 6); d <= Math.Min(255, v + 6); d++)
                    near += shades[d];
                best = Math.Max(best, near);
            }

            return best >= first.Length * 0.95;
        }

        for (var step = 0; step < 3 && start > 0 && Plain(start - 1); step++)
            start--;
        for (var step = 0; step < 3 && end < Samples - 1 && Plain(end + 1); step++)
            end++;
        // Halfway to the next sample on each side, where a border line between two samples sits.
        var spacing = Usable(width) / (double)Samples;
        var left = Math.Max(0, (int)(SampleX(start, width) - spacing / 2));
        var right = end == Samples - 1 ? width : Math.Min(width, (int)(SampleX(end, width) + spacing / 2) + 1);
        return right - left >= width * 0.9 ? null : (left, right);
    }

    /// <summary>The most common colour of the first frame beside the moving part: the page's background.</summary>
    private static SKColor BackgroundOutside(SKBitmap frame, (int Left, int Right) part)
    {
        var counts = new Dictionary<uint, int>();
        var step = Math.Max(1, Math.Min(frame.Width, frame.Height) / 200);
        for (var y = 0; y < frame.Height; y += step)
        {
            for (var x = 0; x < frame.Width; x += step)
            {
                if (x >= part.Left && x < part.Right)
                    continue;
                var key = (uint)frame.GetPixel(x, y);
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }
        }

        return counts.Count == 0 ? SKColors.White : new SKColor(counts.MaxBy(kv => kv.Value).Key);
    }

    /// <summary>The share of rows that show something and match at <paramref name="shift"/> (b's row r against a's row r + shift), every other row.</summary>
    private static double MatchedShare(byte[][] a, byte[][] b, int[] columns, int shift, int top, int bodyEnd)
    {
        var shown = 0;
        var matched = 0;
        for (var r = Math.Max(top, top - shift); r < bodyEnd && r + shift < bodyEnd; r += 2)
        {
            if (Spread(a[r + shift], columns) <= PlainSpread && Spread(b[r], columns) <= PlainSpread)
                continue;
            shown++;
            if (Difference(a[r + shift], b[r], columns) <= MatchTolerance)
                matched++;
        }

        return shown < MinUnsureRows ? 0 : (double)matched / shown;
    }

    /// <summary>The capped mean difference of every other overlap row at one shift, over the given columns.</summary>
    private static double Score(byte[][] a, byte[][] b, int[] columns, int shift, int top, int bodyEnd)
    {
        double total = 0;
        var count = 0;
        for (var r = top; r + shift < bodyEnd; r += 2)
        {
            if (Spread(a[r + shift], columns) <= PlainSpread && Spread(b[r], columns) <= PlainSpread)
                continue;
            total += Math.Min(ScoreCap, Difference(a[r + shift], b[r], columns));
            count++;
        }

        return count == 0 ? double.MaxValue : total / count;
    }

    /// <summary>A step through n items that visits each once and spreads the first visits across all of them.</summary>
    private static int SpreadStride(int n)
    {
        if (n < 3)
            return 1;
        var stride = Math.Max(1, (int)(n * 0.618));
        while (Gcd(stride, n) != 1)
            stride++;
        return stride;
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0)
            (a, b) = (b, a % b);
        return a;
    }

    /// <summary>How much one sample column differs between a shifted by <paramref name="shift"/> rows and b (0: in place).</summary>
    private static double ColumnChange(byte[][] a, byte[][] b, int column, int shift, int start, int end)
    {
        var total = 0;
        var count = 0;
        for (var r = start; r + shift < end; r += 2)
        {
            total += Math.Abs(a[r + shift][column] - b[r][column]);
            count++;
        }

        return count == 0 ? 0 : (double)total / count;
    }

    /// <summary>The typical (median) difference in one column at a shift, so a video's rows don't decide it.</summary>
    private static double MedianChange(byte[][] a, byte[][] b, int column, int shift, int start, int end)
    {
        var values = new List<int>();
        for (var r = start; r + shift < end; r += 3)
            values.Add(Math.Abs(a[r + shift][column] - b[r][column]));
        if (values.Count == 0)
            return double.MaxValue;
        values.Sort();
        return values[values.Count / 2];
    }

    internal static double Difference(byte[] a, byte[] b)
    {
        var total = 0;
        for (var i = 0; i < a.Length; i++)
            total += Math.Abs(a[i] - b[i]);
        return (double)total / a.Length;
    }

    private static double Difference(byte[] a, byte[] b, int[] columns)
    {
        var total = 0;
        foreach (var c in columns)
            total += Math.Abs(a[c] - b[c]);
        return (double)total / columns.Length;
    }

    private static int Spread(byte[] row, int[] columns)
    {
        int low = 255, high = 0;
        foreach (var c in columns)
        {
            low = Math.Min(low, row[c]);
            high = Math.Max(high, row[c]);
        }

        return high - low;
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
            if (spread > PlainSpread)
                return false;
        }

        return true;
    }
}
