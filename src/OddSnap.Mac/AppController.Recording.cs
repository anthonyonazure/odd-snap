using System.Globalization;
using Avalonia.Threading;
using OddSnap.Helpers;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using OddSnap.Mac.UI;

namespace OddSnap.Mac;

/// <summary>Screen recording: pick an area, a window or a screen, record with ScreenCaptureKit, save as MP4 or GIF.</summary>
internal sealed partial class AppController
{
    private NativeJob? _recording;
    private RecordingBarWindow? _recordingBar;
    private int _recordingWidth;
    private int _recordingHeight;

    public bool IsRecording => _recording is not null;

    public Task ToggleRecordingAsync()
    {
        if (_recording is not null)
        {
            StopRecording();
            return Task.CompletedTask;
        }

        return RunExclusiveAsync("recording", waitForKeys: true, delaySeconds: null, async () =>
        {
            if (!RequireNative())
                return;
            var selection = await OverlayAsync("select", null, "--allow-screen");
            if (selection is null)
                return;
            StartRecording(selection);
        });
    }

    /// <summary>The recorder's arguments for a selection the overlay reported. Pure, for tests.</summary>
    internal static List<string> RecordArguments(NativeResult selection, string output, MacSettings settings)
    {
        var args = new List<string> { "record", "--out", output, "--timeout", "14400",
            "--fps", settings.RecordingFps.ToString(CultureInfo.InvariantCulture) };
        if (settings.RecordDesktopAudio) args.Add("--system-audio");
        if (settings.RecordMicrophone) args.Add("--microphone");
        if (selection.String("kind") == "window" && selection.Number("windowId") is { } windowId)
        {
            args.AddRange(["--window", ((long)windowId).ToString(CultureInfo.InvariantCulture)]);
        }
        else
        {
            foreach (var name in new[] { "x", "y", "width", "height" })
                args.AddRange(["--" + name, (selection.Number(name) ?? 0).ToString("0.###", CultureInfo.InvariantCulture)]);
        }

        return args;
    }

    private void StartRecording(NativeResult selection)
    {
        var mp4 = _paths.NewTemporaryCapturePath(".mp4");
        var job = _native.Start(RecordArguments(selection, mp4, _settings), progress =>
        {
            if (progress.String("event") != "started")
                return;
            _recordingWidth = (int)(progress.Number("width") ?? 0);
            _recordingHeight = (int)(progress.Number("height") ?? 0);
            Dispatcher.UIThread.Post(() =>
            {
                _recordingBar?.Close();
                _recordingBar = new RecordingBarWindow(StopRecording, _settings.RecordingFormat == MacRecordingFormat.GIF ? "GIF" : "Video");
                _recordingBar.ShowAtTop();
            });
        });
        _recording = job;
        UpdateRecordMenu();
        MacLog.Info("record", "Recording started.");
        _ = FinishRecordingAsync(job, mp4);
    }

    public void StopRecording()
    {
        if (_recording is null)
            return;
        MacLog.Info("record", "Stopping the recording.");
        _recording.Send("stop");
        _recordingBar?.ShowStopping();
    }

    private async Task FinishRecordingAsync(NativeJob job, string mp4)
    {
        var result = await job.Completion;
        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            _recording = null;
            _recordingBar?.Close();
            _recordingBar = null;
            UpdateRecordMenu();
            if (!result.Ok)
            {
                if (!result.Cancelled || File.Exists(mp4))
                    NoticeWindow.Show(L.T("Recording failed"), result.Error);
                // A failed or cancelled recording leaves nothing behind in the cache.
                TryDelete(mp4);
                return;
            }

            var source = result.String("path") ?? mp4;
            var final = source;
            string? gifNote = null;
            if (_settings.RecordingFormat == MacRecordingFormat.GIF)
            {
                ToastWindow.Show(L.T("Making the GIF"), L.T("This can take a moment for long recordings."));
                var gif = Path.ChangeExtension(mp4, ".gif");
                var converted = await _native.RunAsync(["gif", "--in", source, "--out", gif,
                    "--fps", _settings.GifFps.ToString(CultureInfo.InvariantCulture),
                    "--width", _settings.GifMaxWidth.ToString(CultureInfo.InvariantCulture)]);
                if (!converted.Ok)
                {
                    TryDelete(gif);
                    if (converted.String("code") == "too-long")
                        NoticeWindow.Show(L.T("Too long for a GIF"), converted.Error);
                    else
                        NoticeWindow.Show(L.T("GIF failed"), converted.Error + " The MP4 was kept.");
                }
                else
                {
                    TryDelete(source);
                    final = gif;
                    gifNote = converted.String("note");
                }
            }

            var seconds = result.Number("seconds") ?? 0;
            var saved = SaveRecording(final, seconds);
            new MacPasteboard().WriteFileUrl(saved);
            if (gifNote is not null)
                MacLog.Info("record", gifNote);
            ShowRecordingCard(saved, seconds, _recordingWidth, _recordingHeight, onClipboard: true);
            SendAutomatically(saved, new OddSnap.Services.Destinations.DestinationCaptureInfo(_recordingWidth, _recordingHeight), _recordingCard);
        });
    }

    private RecordingCardWindow? _recordingCard;

    /// <summary>The card after a recording: play it, turn it into a GIF, show it in Finder or copy it.</summary>
    internal Avalonia.Controls.Window ShowRecordingCard(string path, double seconds, int width, int height, bool onClipboard)
    {
        _recordingCard?.Close();
        _card?.Close();
        _recordingCard = new RecordingCardWindow(this, path, seconds, width, height, onClipboard);
        _recordingCard.Closed += (_, _) => _recordingCard = null;
        _recordingCard.ShowNear();
        return _recordingCard;
    }

    /// <summary>Moves a finished recording to the save folder (or the history folder) and records it.</summary>
    private string SaveRecording(string file, double seconds)
    {
        var extension = Path.GetExtension(file);
        var now = DateTime.Now;
        string target;
        if (_settings.SaveToFile)
        {
            var name = CapturePipelineNames.Safe(FileNameTemplate.Format(_settings.FileNameTemplate, _recordingWidth, _recordingHeight, null)) + extension;
            target = CaptureSavePath.BuildAvailablePath(_settings.SaveDirectory, name, _settings.SaveInMonthlyFolders, now);
        }
        else
        {
            target = CaptureSavePath.GetAvailablePath(Path.Combine(CaptureSavePath.GetMonthDirectory(_paths.HistoryDirectory, now), $"oddsnap_{now:yyyyMMdd_HHmmss_fff}{extension}"));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(file, target);
        if (_settings.SaveHistory)
            _history.Add(target, _recordingWidth, _recordingHeight, now);
        MacLog.Info("record", $"Saved a {seconds:0}s recording.");
        return target;
    }

    internal static string FormatDuration(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return span.TotalHours >= 1 ? span.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : span.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    private void UpdateRecordMenu()
    {
        SendMenuState();
        if (_recordMenuItem is not null)
            _recordMenuItem.Header = RecordTitle(_settings.RecordingFormat, _recording is not null);
    }
}

/// <summary>File-name cleanup shared by captures and recordings.</summary>
internal static class CapturePipelineNames
{
    public static string Safe(string name) => Capture.CapturePipeline.MakeFinderSafe(name);
}
