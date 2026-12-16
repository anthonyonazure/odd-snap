using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OddSnap.Helpers;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using OddSnap.Mac.UI;
using OddSnap.Services;

namespace OddSnap.Mac;

/// <summary>
/// Recordings after they are saved: their thumbnails (a first frame, cached), playing them,
/// copying them, and turning a video into a GIF, which keeps the video and adds the GIF to
/// History.
/// </summary>
internal sealed partial class AppController
{
    private string ThumbnailDirectory => Path.Combine(_paths.CacheDirectory, "thumbnails");

    /// <summary>What the Record item says: video or GIF, or Stop while recording.</summary>
    internal static string RecordTitle(MacRecordingFormat format, bool recording) =>
        recording ? L.T("Stop recording") : format == MacRecordingFormat.GIF ? L.T("Record GIF") : L.T("Record Video");

    /// <summary>The small line under Record: the format, unless a shortcut is shown instead.</summary>
    internal static string RecordDetail(MacRecordingFormat format) => format == MacRecordingFormat.GIF ? "GIF" : L.T("MP4 video");

    internal static bool IsRecordingEntry(HistoryEntry entry) => entry.Kind is HistoryKind.Video or HistoryKind.Gif;

    /// <summary>
    /// A first-frame thumbnail for a video (drawn once by the helper, then cached by file and
    /// date), with the recording's length. GIFs are read directly by the history grid.
    /// </summary>
    public async Task<(string? Path, double Seconds)> RecordingThumbnailAsync(string videoPath)
    {
        try
        {
            var info = new FileInfo(videoPath);
            if (!info.Exists)
                return (null, 0);
            var key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{info.FullName}|{info.LastWriteTimeUtc.Ticks}")))[..16];
            Directory.CreateDirectory(ThumbnailDirectory);
            var png = Path.Combine(ThumbnailDirectory, key + ".png");
            var length = Path.Combine(ThumbnailDirectory, key + ".seconds");
            if (File.Exists(png) && File.Exists(length) &&
                double.TryParse(await File.ReadAllTextAsync(length), NumberStyles.Float, CultureInfo.InvariantCulture, out var cached))
                return (png, cached);
            if (!_native.Available)
                return (null, 0);
            var result = await _native.RunAsync(["thumbnail", "--in", videoPath, "--out", png, "--width", "480"]);
            if (!result.Ok)
            {
                MacLog.Warn("thumbnail", $"No thumbnail for {info.Name}: {result.Error}");
                return (null, 0);
            }

            var seconds = result.Number("seconds") ?? 0;
            await File.WriteAllTextAsync(length, seconds.ToString(CultureInfo.InvariantCulture));
            return (png, seconds);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MacLog.Warn("thumbnail", ex.Message);
            return (null, 0);
        }
    }

    public void PlayRecording(string path) => MacShell.Open(path);

    /// <summary>Puts the file itself on the clipboard, ready to paste into a message or Finder.</summary>
    public bool CopyFile(string path) => new MacPasteboard().WriteFileUrl(path);

    /// <summary>
    /// Makes a GIF from a video, beside it (the video is kept), adds it to History and says where
    /// it went. Returns the GIF's path, or null when it could not be made.
    /// </summary>
    public async Task<string?> SaveRecordingAsGifAsync(string videoPath)
    {
        if (!RequireNative() || !File.Exists(videoPath))
            return null;
        var gif = CaptureSavePath.GetAvailablePath(Path.ChangeExtension(videoPath, ".gif"));
        MacLog.Info("record", $"Making a GIF from {Path.GetFileName(videoPath)}.");
        ToastWindow.Show(L.T("Making the GIF"), L.T("This can take a moment for long recordings."));
        var converted = await _native.RunAsync(["gif", "--in", videoPath, "--out", gif,
            "--fps", _settings.GifFps.ToString(CultureInfo.InvariantCulture),
            "--width", _settings.GifMaxWidth.ToString(CultureInfo.InvariantCulture)]);
        if (!converted.Ok)
        {
            TryDelete(gif);
            if (converted.String("code") == "too-long")
                NoticeWindow.Show(L.T("Too long for a GIF"), converted.Error);
            else
                NoticeWindow.Show(L.T("GIF failed"), converted.Error + " The video is unchanged.");
            return null;
        }

        var width = (int)(converted.Number("width") ?? 0);
        var frame = ImageFiles.TryReadGifSize(gif, out var w, out var h) ? (w, h) : (width, 0);
        if (_settings.SaveHistory)
            _history.Add(gif, frame.Item1, frame.Item2, DateTime.Now);
        var note = converted.String("note");
        MacLog.Info("record", $"Saved {Path.GetFileName(gif)}. {note}");
        SendAutomatically(gif, new OddSnap.Services.Destinations.DestinationCaptureInfo(frame.Item1, frame.Item2), null);
        ToastWindow.Show(L.T("GIF saved"), Path.GetFileName(gif) + (note is null ? "" : $" · {note}"),
            actionLabel: L.T("Show in Finder"), action: () => MacShell.RevealInFinder(gif),
            secondLabel: L.T("Open"), second: () => MacShell.Open(gif));
        return gif;
    }
}
