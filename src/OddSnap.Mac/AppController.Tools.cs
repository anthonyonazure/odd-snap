using System.Globalization;
using OddSnap.Mac.Capture;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using OddSnap.Mac.UI;
using SkiaSharp;

namespace OddSnap.Mac;

/// <summary>The tools that start from OddSnap's overlay: text, codes, colours, the ruler, stickers, upscaling and scrolling capture.</summary>
internal sealed partial class AppController
{
    private bool RequireNative()
    {
        if (_native.Available)
            return true;
        NoticeWindow.Show(L.T("This copy of OddSnap is incomplete"), "The native helper is missing. Install OddSnap from its zip and try again.");
        return false;
    }

    /// <summary>Shows the overlay in a mode and returns the helper's answer (null when cancelled or failed).</summary>
    private async Task<NativeResult?> OverlayAsync(string mode, string? outPath = null, params string[] extra)
    {
        var args = new List<string> { "overlay", "--mode", mode, "--timeout", "300" };
        if (_settings.ConfirmSelectionWithEnter)
            args.Add("--confirm-with-return");
        if (outPath is not null)
            args.AddRange(["--out", outPath]);
        args.AddRange(extra);
        if (TakeScript() is { } script)
            args.AddRange(["--script", script]);
        var result = await _native.RunAsync(args);
        if (result.Cancelled)
        {
            MacLog.Info("overlay", $"Selection screen ({mode} mode) cancelled: {result.String("reason") ?? "cancelled"}.");
            return null;
        }

        if (!result.Ok)
        {
            MacLog.Warn("overlay", $"Selection screen ({mode} mode) failed: {result.Error}");
            NoticeWindow.Show(L.T("That didn't work"), result.Error);
            return null;
        }

        if (result.String("by") is { } by)
            MacLog.Info("overlay", $"Selection screen ({mode} mode): area chosen by {by}.");

        return result;
    }

    /// <summary>Drags an area on the frozen screen and returns the cropped PNG's path.</summary>
    private async Task<string?> SelectAreaImageAsync()
    {
        var path = _paths.NewTemporaryCapturePath();
        var result = await OverlayAsync("area", path);
        return result is not null && File.Exists(path) ? path : null;
    }

    // ── Text recognition and translation ───────────────────────────────────────

    public Task RecognizeTextAsync() =>
        RunExclusiveAsync("text recognition", waitForKeys: true, delaySeconds: 0, async () =>
        {
            if (!RequireNative())
                return;
            var image = await SelectAreaImageAsync();
            if (image is null)
                return;
            await RecognizeTextInFileAsync(image, deleteAfter: true);
        });

    /// <summary>Reads the text in a picture and shows it; <paramref name="translate"/> also translates it at once.</summary>
    public async Task RecognizeTextInFileAsync(string imagePath, bool deleteAfter = false, bool translate = false)
    {
        using var hold = HoldCacheFile(imagePath);
        var args = new List<string> { "ocr", "--in", imagePath };
        if (!string.IsNullOrWhiteSpace(_settings.OcrLanguages))
            args.AddRange(["--languages", _settings.OcrLanguages]);
        var result = await _native.RunAsync(args);
        if (deleteAfter)
            TryDelete(imagePath);
        if (!result.Ok)
        {
            NoticeWindow.Show(L.T("Text recognition failed"), result.Error);
            return;
        }

        var text = result.String("text") ?? "";
        if (string.IsNullOrWhiteSpace(text))
        {
            ToastWindow.Show(L.T("No text found"), L.T("OddSnap couldn't find any text in that area."));
            return;
        }

        if (_settings.SaveHistory)
            _history.AddOcr(text);
        if (_settings.CopyRecognizedText)
            new MacPasteboard().WriteText(text);
        var window = new OcrResultWindow(this, text, translateNow: translate);
        MacShell.ActivateApp();
        window.Show();
        window.Activate();
    }

    public async Task<(bool Ok, string Text)> TranslateAsync(string text, string from, string to)
    {
        if (!RequireNative())
            return (false, "");
        var file = Path.Combine(_paths.CacheDirectory, $"translate-{Guid.NewGuid():N}.txt");
        Directory.CreateDirectory(_paths.CacheDirectory);
        await File.WriteAllTextAsync(file, text);
        try
        {
            var result = await _native.RunAsync(["translate", "--in", file, "--from", from, "--to", to]);
            return result.Ok ? (true, result.String("text") ?? "") : (false, result.Error);
        }
        finally
        {
            TryDelete(file);
        }
    }

    // ── QR and barcodes ─────────────────────────────────────────────────────────

    public Task ScanCodeAsync() =>
        RunExclusiveAsync("code scan", waitForKeys: true, delaySeconds: 0, async () =>
        {
            if (!RequireNative())
                return;
            var image = await SelectAreaImageAsync();
            if (image is null)
                return;
            await ScanCodesInFileAsync(image, deleteAfter: true);
        });

    /// <summary>Reads the QR codes and barcodes in a picture, copies them and offers to open a link.</summary>
    public async Task ScanCodesInFileAsync(string imagePath, bool deleteAfter = false)
    {
        if (!RequireNative())
            return;
        using var hold = HoldCacheFile(imagePath);
        var result = await _native.RunAsync(["barcodes", "--in", imagePath]);
        if (deleteAfter)
            TryDelete(imagePath);
        if (!result.Ok)
        {
            NoticeWindow.Show(L.T("Scan failed"), result.Error);
            return;
        }

        var codes = ReadCodes(result);
        if (codes.Count == 0)
        {
            ToastWindow.Show(L.T("No code found"), L.T("OddSnap couldn't find a QR code or barcode in that picture."));
            return;
        }

        if (_settings.SaveHistory)
        {
            foreach (var (text, format) in codes)
                _history.AddCode(text, format);
        }

        var joined = string.Join(Environment.NewLine, codes.Select(c => c.Text));
        new MacPasteboard().WriteText(joined);
        var first = codes[0].Text;
        var isLink = IsWebLink(first);
        ToastWindow.Show(L.T("Code copied"), first, actionLabel: isLink ? L.T("Open link") : null, action: isLink ? () => MacShell.Open(first) : null);
    }

    /// <summary>Only http and https links are ever opened; anything else could launch an app or a file.</summary>
    internal static bool IsWebLink(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    internal static List<(string Text, string Format)> ReadCodes(NativeResult result)
    {
        var codes = new List<(string, string)>();
        if (result.Root.TryGetProperty("codes", out var list) && list.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                var text = item.TryGetProperty("text", out var t) ? t.GetString() : null;
                var format = item.TryGetProperty("format", out var f) ? f.GetString() ?? "" : "";
                if (!string.IsNullOrEmpty(text))
                    codes.Add((text, format));
            }
        }

        return codes;
    }

    // ── Colour picker and ruler ─────────────────────────────────────────────────

    public Task PickColorAsync() =>
        RunExclusiveAsync("colour picker", waitForKeys: true, delaySeconds: 0, async () =>
        {
            if (!RequireNative())
                return;
            var result = await OverlayAsync("picker");
            var hex = result?.String("hex");
            if (hex is null)
                return;
            if (_settings.SaveHistory)
                _history.AddColor(hex);
            new MacPasteboard().WriteText(hex);
            ToastWindow.Show(L.T("Color picked"), hex, swatchHex: hex);
        });

    public Task RulerAsync() =>
        RunExclusiveAsync("ruler", waitForKeys: true, delaySeconds: 0, async () =>
        {
            if (!RequireNative())
                return;
            var result = await OverlayAsync("ruler");
            if (result is null)
                return;
            var text = RulerText(result.Number("pixelWidth") ?? 0, result.Number("pixelHeight") ?? 0, result.Number("pixelLength") ?? 0);
            new MacPasteboard().WriteText(text);
            ToastWindow.Show(L.T("Measurement copied"), text);
        });

    internal static string RulerText(double width, double height, double length) =>
        string.Format(CultureInfo.InvariantCulture, "{0:0} × {1:0} px, {2:0} px long", width, height, length);

    // ── Stickers and upscaling ──────────────────────────────────────────────────

    public Task StickerFromSelectionAsync() =>
        RunExclusiveAsync("sticker", waitForKeys: true, delaySeconds: 0, async () =>
        {
            if (!RequireNative())
                return;
            var image = await SelectAreaImageAsync();
            if (image is null)
                return;
            await MakeStickerAsync(image, deleteSource: true);
        });

    /// <summary>
    /// Cuts the subject out on the Mac and keeps it with the history's stickers. When Apple's
    /// cut-out finds no subject (a landscape, a page of text), it says so plainly and offers a
    /// sticker of the whole picture instead.
    /// </summary>
    public async Task MakeStickerAsync(string imagePath, bool deleteSource = false, bool wholePicture = false)
    {
        Directory.CreateDirectory(_paths.StickerDirectory);
        var output = Path.Combine(_paths.StickerDirectory, $"sticker_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
        using var hold = HoldCacheFile(imagePath);
        var args = StickerArguments(imagePath, output, _settings.StickerAddStroke, _settings.StickerAddShadow, wholePicture);
        MacLog.Info("sticker", $"Making a {(wholePicture ? "whole-picture" : "cut-out")} sticker from {Path.GetFileName(imagePath)}.");
        var result = await _native.RunAsync(args);
        if (!result.Ok)
        {
            if (IsNoSubject(result))
            {
                MacLog.Warn("sticker", "No subject found; offered a whole-picture sticker.");
                // The picture is kept until the person chooses.
                var chosen = false;
                var noticeHold = HoldCacheFile(imagePath);
                NoticeWindow.Show(L.T("No clear subject found"),
                    L.T("Stickers cut out one main object, such as a person, a pet or a product. Landscapes, pages of text and busy scenes usually don't have one. Select closer around the object, or make a sticker of the whole picture."),
                    L.T("Sticker of Whole Picture"),
                    () =>
                    {
                        chosen = true;
                        _ = MakeStickerAsync(imagePath, deleteSource, wholePicture: true);
                    },
                    closed: () =>
                    {
                        noticeHold.Dispose();
                        if (deleteSource && !chosen)
                            TryDelete(imagePath);
                    });
                return;
            }

            if (deleteSource)
                TryDelete(imagePath);
            MacLog.Warn("sticker", $"Sticker failed: {result.Error}");
            NoticeWindow.Show(L.T("Sticker failed"), result.Error);
            return;
        }

        if (deleteSource)
            TryDelete(imagePath);
        MacLog.Info("sticker", $"Made a {result.Number("width")}x{result.Number("height")} sticker.");
        ShowProcessedImage(output, copy: true);
    }

    internal static List<string> StickerArguments(string input, string output, bool stroke, bool shadow, bool wholePicture)
    {
        var args = new List<string> { "subject", "--in", input, "--out", output };
        if (stroke) args.Add("--stroke");
        if (shadow) args.Add("--shadow");
        if (wholePicture) args.Add("--whole");
        return args;
    }

    internal static bool IsNoSubject(NativeResult result) => result.String("code") == "no-subject";

    public Task UpscaleFromSelectionAsync() =>
        RunExclusiveAsync("upscale", waitForKeys: true, delaySeconds: 0, async () =>
        {
            if (!RequireNative())
                return;
            var image = await SelectAreaImageAsync();
            if (image is null)
                return;
            await UpscaleAsync(image, deleteSource: true);
        });

    public async Task UpscaleAsync(string imagePath, bool deleteSource = false)
    {
        using var hold = HoldCacheFile(imagePath);
        var output = _paths.NewTemporaryCapturePath();
        var args = new List<string> { "upscale", "--in", imagePath, "--out", output, "--scale", _settings.UpscaleFactor.ToString(CultureInfo.InvariantCulture) };
        if (_settings.UpscaleAllowModelDownload)
            args.Add("--allow-download");
        ToastWindow.Show(L.T("Upscaling"), L.T("This can take a few seconds."));
        var result = await _native.RunAsync(args);
        if (deleteSource)
            TryDelete(imagePath);
        if (!result.Ok)
        {
            NoticeWindow.Show(L.T("Upscale failed"), result.Error);
            return;
        }

        MacLog.Info("upscale", $"Engine {result.String("engine")}. {result.String("note")}");
        await FinishCaptureAsync(output, null);
        if (result.String("engine") == "resample")
            ToastWindow.Show(L.T("Upscaled"), "Apple's on-device upscaler wasn't available, so this used high-quality resampling. " + (result.String("note") ?? ""));
    }

    /// <summary>Records an image made by a tool (a sticker) in history, copies it and shows the card.</summary>
    private void ShowProcessedImage(string path, bool copy)
    {
        var png = File.ReadAllBytes(path);
        if (!ImageFiles.TryReadPngSize(png, out var width, out var height))
            return;
        var entry = _settings.SaveHistory ? _history.Add(path, width, height, DateTime.Now) : null;
        var copied = copy && new MacPasteboard().WritePng(png);
        ShowCard(new CaptureOutput(path, png, width, height, DateTime.Now, false, copied, entry));
    }

    // ── Scrolling capture ───────────────────────────────────────────────────────

    public Task ScrollingCaptureAsync() =>
        RunExclusiveAsync("scrolling capture", waitForKeys: true, delaySeconds: 0, async () =>
        {
            if (!RequireNative())
                return;
            var probe = await _native.RunAsync(["probe"]);
            if (probe.Bool("postEvents") != true)
            {
                MacLog.Info("scroll", "Accessibility is off for OddSnap, so it showed how to turn it on.");
                ShowAccessibilityHelp();
                return;
            }

            // A single click picks the part of a window that scrolls; a dragged box works too.
            var selection = await OverlayAsync("select", null, "--pick-scroll");
            if (selection is null)
                return;
            MacLog.Info("scroll", $"Scrolling {Fmt(selection.Number("width"))} x {Fmt(selection.Number("height"))} at {Fmt(selection.Number("x"))}, {Fmt(selection.Number("y"))}.");
            var dir = Path.Combine(_paths.CacheDirectory, $"scroll-{Guid.NewGuid():N}");
            var args = new List<string>
            {
                // A step takes one to two seconds (measured, and waiting for the view to settle; up to about
                // three on a page with a video playing), so the time allowed grows with the longest capture
                // setting: 6 minutes at 60 steps.
                "scroll-capture", "--out-dir", dir, "--timeout", (_settings.ScrollMaxFrames * 4 + 120).ToString(CultureInfo.InvariantCulture),
                "--max-frames", _settings.ScrollMaxFrames.ToString(CultureInfo.InvariantCulture),
                "--x", Fmt(selection.Number("x")), "--y", Fmt(selection.Number("y")),
                "--width", Fmt(selection.Number("width")), "--height", Fmt(selection.Number("height")),
            };
            var result = await _native.RunAsync(args);
            if (!result.Ok)
            {
                if (result.Error == "accessibility")
                {
                    MacLog.Info("scroll", "Accessibility is off for OddSnap, so it showed how to turn it on.");
                    ShowAccessibilityHelp();
                }
                else if (result.Cancelled)
                {
                    MacLog.Info("scroll", "Scrolling capture was cancelled.");
                }
                else
                {
                    MacLog.Warn("scroll", $"Scrolling capture failed: {result.Error}");
                    NoticeWindow.Show(L.T("Scrolling capture failed"), result.Error);
                }

                TryDeleteDirectory(dir);
                return;
            }

            var frames = result.Strings("frames");
            var joined = _paths.NewTemporaryCapturePath();
            StitchResult? stitch = null;
            try
            {
                var expected = ScrollRecord.ExpectedShifts(result.Root);
                stitch = await Task.Run(() => StitchFrames(frames, joined, result.Number("scale") ?? 2, expected));
            }
            catch (Exception ex)
            {
                MacLog.Error("scroll", ex, "Joining the frames failed.");
            }
            finally
            {
                // For checks only: ODDSNAP_KEEP_SCROLL_FRAMES=1 leaves the frames for a closer look.
                if (Environment.GetEnvironmentVariable("ODDSNAP_KEEP_SCROLL_FRAMES") == "1")
                    MacLog.Info("scroll", $"Kept the frames in {dir}.");
                else
                    TryDeleteDirectory(dir);
            }

            if (stitch is null)
            {
                TryDelete(joined);
                NoticeWindow.Show(L.T("Scrolling capture failed"), "The frames could not be joined.");
                return;
            }

            var stoppedBy = result.String("stoppedBy");
            var stopDetail = result.String("stopDetail");
            MacLog.Info("scroll", $"{frames.Count} frames, {stitch.FramesUsed} joined, stopped by {stoppedBy}{(string.IsNullOrEmpty(stopDetail) ? "" : $" ({stopDetail})")}, last scrolled with {result.String("style") ?? "?"} steps{(stitch.Truncated ? ", cut at the size limit" : "")}.");
            // The written record of every step, so a report can be diagnosed from the log alone.
            MacLog.Info("scroll", "Steps: " + ScrollRecord.Describe(ScrollRecord.Parse(result.Root)) + ".");
            var tools = result.Strings("tools");
            if (tools.Count > 0)
                MacLog.Info("scroll", $"Apps on this Mac that can change scroll events: {string.Join(", ", tools)}; plain steps and wheel clicks were sent past them.");
            if (stitch.Notes.Count > 0)
                MacLog.Info("scroll", "Joining: " + string.Join(" ", stitch.Notes.Take(4)) + (stitch.Notes.Count > 4 ? $" ({stitch.Notes.Count - 4} more)" : ""));
            if (stitch.MovingPart is { } part)
                MacLog.Info("scroll", $"Only the middle scrolled (pixels {part.Left} to {part.Right}); the still sides are kept once, at the top.");
            if (stitch.NothingJoined)
            {
                // One screen would look like a finished scroll, so save nothing and say why.
                TryDelete(joined);
                MacLog.Warn("scroll", "The window changed, but no frame lined up with the first; saved nothing.");
                NoticeWindow.Show(L.T("Couldn't join the page"), ScrollCouldNotJoinText);
                return;
            }

            await FinishCaptureAsync(joined, MacShell.FrontmostAppName(), CaptureSource.Scrolling, CaptureArea.From(selection));
            // Frames that changed only where something plays in place (a video) did not scroll either.
            if (stoppedBy == "no-movement" || (frames.Count > 1 && stitch.FramesUsed == 1))
            {
                // Say so, rather than leave one screen looking like a finished scroll.
                MacLog.Warn("scroll", stoppedBy == "no-movement"
                    ? "Nothing moved: every kind of scrolling was tried on that window."
                    : "Nothing scrolled: only something playing in place (a video) changed.");
                ToastWindow.Show(L.T("Nothing scrolled"), ScrollDidNotMoveText);
            }
            else if (stitch.ExtraRows * 5 < stitch.FrameHeight)
            {
                // Less than a fifth of a screen was added: say so, rather than leave one screen looking like a finished scroll.
                MacLog.Warn("scroll", $"The page moved only {stitch.ExtraRows / Math.Max(1, result.Number("scale") ?? 2):0} points in all.");
                ToastWindow.Show(L.T("Barely scrolled"), ScrollBarelyMovedText);
            }
            else if (stoppedBy == "max-frames")
            {
                // The page went on: say where the capture stopped, rather than leave it looking finished.
                MacLog.Warn("scroll", $"Stopped at the longest capture setting ({_settings.ScrollMaxFrames} steps) before the end of the page.");
                ToastWindow.Show(L.T("Page cut short"), ScrollFrameLimitText);
            }
            else if (stitch.Truncated)
            {
                ToastWindow.Show(L.T("Page cut short"), "The page was longer than OddSnap can join into one picture, so the capture stops part way down.");
            }
            else if (stitch.FramesLost > 0)
            {
                // Say so rather than hand over a page with a hole in it.
                MacLog.Warn("scroll", $"{stitch.FramesLost} frames that scrolled could not be lined up; part of the page may be missing.");
                ToastWindow.Show(L.T("Part of the page may be missing"), ScrollFramesLostText);
            }
            else if (stitch.StoppedEarly)
            {
                MacLog.Warn("scroll", "Frames stopped lining up part way down; the capture ends there.");
                ToastWindow.Show(L.T("Page cut short"), ScrollStoppedEarlyText);
            }
        });

    /// <summary>Joins the frame files, reading one at a time, and writes the PNG. Null when nothing could be joined.</summary>
    private static StitchResult? StitchFrames(IReadOnlyList<string> paths, string output, double scale, IReadOnlyList<int?> expected)
    {
        if (paths.Count == 0)
            return null;
        var result = ScrollStitcher.Stitch(paths.Count, i => SKBitmap.Decode(paths[i]), ownsFrames: true, expected: expected);
        if (result.Image is null)
            return null;
        using (result.Image)
        using (var image = SKImage.FromBitmap(result.Image))
        using (var data = image.Encode(SKEncodedImageFormat.Png, 100))
        {
            var dpi = 72.0 * Math.Max(1, scale);
            var ppm = (uint)Math.Round(dpi / 0.0254);
            var phys = new byte[9];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(phys, ppm);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(phys.AsSpan(4), ppm);
            phys[8] = 1;
            File.WriteAllBytes(output, PngDensity.WithPhys(data.ToArray(), phys));
        }

        return result;
    }

    /// <summary>Shown when frames that scrolled could not be lined up, so part of the page may be missing.</summary>
    internal const string ScrollFramesLostText =
        "Some steps of the page could not be lined up with the rest, so part of it may be missing. " +
        "Try again, or click just the part that scrolls.";

    /// <summary>Shown when the capture reached the longest capture setting before the end of the page.</summary>
    internal const string ScrollFrameLimitText =
        "The page went on past the longest capture set in Settings, under Tools, so this capture stops there. " +
        "Choose a longer one to capture more.";

    /// <summary>Shown when the page moved only a little in all, so the capture is about one screen.</summary>
    internal const string ScrollBarelyMovedText =
        "The page moved only a little when OddSnap scrolled it, so this capture is about one screen. " +
        "If the page is longer, scroll back to the top and try again.";

    /// <summary>Shown when no kind of scrolling moved the window, so the capture is a single screen.</summary>
    internal const string ScrollDidNotMoveText =
        "The window didn't move when OddSnap scrolled it, so this capture is one screen. " +
        "If the page was already at the bottom, scroll back up and try again.";

    /// <summary>Shown when frames stopped lining up part way down the page.</summary>
    internal const string ScrollStoppedEarlyText =
        "Part way down, the pieces stopped lining up, so the capture ends there and the rest of the page is missing. " +
        "Try again, or click just the part that scrolls.";

    /// <summary>Shown when the window changed but no frame could be lined up with the first, so nothing was saved.</summary>
    internal const string ScrollCouldNotJoinText =
        "The frames didn't line up into one page, so OddSnap saved nothing rather than one screen. " +
        "Try again, or click just the part that scrolls instead of dragging a box around the whole window.";

    private void ShowAccessibilityHelp()
    {
        NoticeWindow.Show(
            L.T("OddSnap needs Accessibility to scroll"),
            "Scrolling capture scrolls the window for you, which macOS only allows with the Accessibility switch. " +
            "Open System Settings, Privacy & Security, Accessibility, and turn on OddSnap. Then start scrolling capture again.");
        MacShell.Open("x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility");
    }

    private static string Fmt(double? value) => (value ?? 0).ToString("0.###", CultureInfo.InvariantCulture);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
