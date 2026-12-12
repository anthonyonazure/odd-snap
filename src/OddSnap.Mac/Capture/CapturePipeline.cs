using OddSnap.Helpers;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using OddSnap.Services;

namespace OddSnap.Mac.Capture;

/// <summary>A finished capture, ready for the after-capture card and the editor.</summary>
internal sealed record CaptureOutput(
    string FilePath,
    byte[] Png,
    int Width,
    int Height,
    DateTime CapturedAt,
    bool SavedToFolder,
    bool Copied,
    HistoryEntry? HistoryEntry)
{
    /// <summary>Where it was on screen, when known; the card can sit under it, and Capture Again reuses it.</summary>
    public CaptureArea? Area { get; init; }

    /// <summary>What made it, for Capture Again: an area, a window, the full screen or a scrolling capture; null for a file opened later.</summary>
    public CaptureSource? Source { get; init; }
}

/// <summary>What made a capture, so the card's Capture Again can do the same again.</summary>
internal enum CaptureSource
{
    Area,
    Window,
    FullScreen,
    Scrolling,
}

/// <summary>
/// Everything that happens to a screenshot after it is taken, in the order the Windows app does
/// it: save it (to the save folder, or the history folder when saving is off), record it in
/// history, and copy it to the clipboard unless the person chose preview only.
/// </summary>
internal sealed class CapturePipeline
{
    private readonly MacPaths _paths;
    private readonly Func<MacSettings> _settings;
    private readonly IClipboardWriter _clipboard;
    private readonly MacHistory? _history;

    public CapturePipeline(MacPaths paths, Func<MacSettings> settings, IClipboardWriter clipboard, MacHistory? history)
    {
        _paths = paths;
        _settings = settings;
        _clipboard = clipboard;
        _history = history;
    }

    public CaptureOutput Process(string temporaryPng, DateTime capturedAt, string? frontmostAppName)
    {
        var settings = _settings();
        var png = File.ReadAllBytes(temporaryPng);
        if (!ImageFiles.TryReadPngSize(png, out var width, out var height))
            throw new InvalidDataException("The screenshot is not a readable PNG.");

        var extension = ImageFiles.Extension(settings.CaptureImageFormat);
        string? keptPath = null;
        var savedToFolder = false;

        if (settings.SaveToFile)
        {
            var name = FileNameTemplate.Format(settings.FileNameTemplate, width, height, frontmostAppName);
            name = MakeFinderSafe(name) + extension;
            keptPath = CaptureSavePath.BuildAvailablePath(settings.SaveDirectory, name, settings.SaveInMonthlyFolders, capturedAt);
            ImageFiles.Write(png, keptPath, settings.CaptureImageFormat, settings.JpegQuality);
            savedToFolder = true;
        }
        else if (settings.SaveHistory)
        {
            var name = $"oddsnap_{capturedAt:yyyyMMdd_HHmmss_fff}{extension}";
            keptPath = CaptureSavePath.GetAvailablePath(
                Path.Combine(CaptureSavePath.GetMonthDirectory(_paths.HistoryDirectory, capturedAt), name));
            ImageFiles.Write(png, keptPath, settings.CaptureImageFormat, settings.JpegQuality);
        }

        HistoryEntry? entry = null;
        if (keptPath is not null && settings.SaveHistory && _history is not null)
            entry = _history.Add(keptPath, width, height, capturedAt);

        var copied = settings.AfterCapture != AfterCaptureAction.PreviewOnly && _clipboard.WritePng(png);

        if (keptPath is null)
        {
            // Neither saving nor history is on: keep the capture in the cache folder so the card
            // and editor can still use it this session.
            keptPath = temporaryPng;
        }
        else
        {
            TryDelete(temporaryPng);
        }

        MacLog.Info("capture", $"Captured {width}x{height}; saved={savedToFolder}; copied={copied}; history={entry is not null}.");
        return new CaptureOutput(keptPath, png, width, height, capturedAt, savedToFolder, copied, entry);
    }

    /// <summary>
    /// Writes an edited image back over the capture's file and refreshes clipboard and history.
    /// </summary>
    public CaptureOutput ReplaceWithEdited(CaptureOutput original, byte[] editedPng, bool copy)
    {
        var settings = _settings();
        if (!ImageFiles.TryReadPngSize(editedPng, out var width, out var height))
            throw new InvalidDataException("The edited image is not a readable PNG.");

        var (target, format) = EditedTarget(original.FilePath);
        ImageFiles.Write(editedPng, target, format, settings.JpegQuality);
        if (target == original.FilePath)
            _history?.Update(original.FilePath, width, height);
        var copied = copy && _clipboard.WritePng(editedPng);
        return original with { FilePath = target, Png = editedPng, Width = width, Height = height, Copied = copied || original.Copied };
    }

    /// <summary>
    /// Where an edit is written: over a PNG or JPEG in its own format, or, for any other format
    /// (HEIC, TIFF, GIF and so on), to a new PNG beside the original, which is left untouched.
    /// </summary>
    internal static (string Path, MacImageFormat Format) EditedTarget(string original)
    {
        var extension = Path.GetExtension(original).ToLowerInvariant();
        return extension switch
        {
            ".png" => (original, MacImageFormat.Png),
            ".jpg" or ".jpeg" => (original, MacImageFormat.Jpeg),
            _ => (CaptureSavePath.GetAvailablePath(Path.ChangeExtension(original, ".png")), MacImageFormat.Png),
        };
    }

    /// <summary>Colons show as slashes in Finder, so they become dashes in file names.</summary>
    internal static string MakeFinderSafe(string name) => name.Replace(':', '-');

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
    }
}
