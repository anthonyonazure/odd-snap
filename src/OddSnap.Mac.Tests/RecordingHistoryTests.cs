using OddSnap.Mac.Hotkeys;
using OddSnap.Mac.Services;
using OddSnap.Mac.UI;
using OddSnap.Services;
using Xunit;

namespace OddSnap.Mac.Tests;

/// <summary>
/// Recordings belong in History like screenshots: Anthony's 8-second recording was saved and
/// recorded in the history database, but the History window only listed screenshots and stickers.
/// </summary>
public sealed class RecordingHistoryTests
{
    [Fact]
    public void ASavedRecordingIsListedInHistory()
    {
        using var home = new TempHome();
        var history = new MacHistory(home.Paths);
        history.Load();
        var video = Path.Combine(home.Root, "2026-12-07-14-25-13-4fbe.mp4");
        File.WriteAllBytes(video, [0, 0, 0, 24]);
        var gif = Path.Combine(home.Root, "2026-12-07-14-30-00-aaaa.gif");
        File.WriteAllBytes(gif, [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 0x80, 0x02, 0xE0, 0x01]);
        var shot = Path.Combine(home.Root, "shot.png");
        File.WriteAllBytes(shot, TestImages.Png(3, 3));
        history.Add(video, 670, 1770, DateTime.Now);
        history.Add(gif, 640, 480, DateTime.Now);
        history.Add(shot, 3, 3, DateTime.Now);

        var all = HistoryWindow.Shown(history.Entries, HistoryFilter.All);
        Assert.Contains(all, e => e.FilePath == video && e.Kind == HistoryKind.Video);
        Assert.Contains(all, e => e.FilePath == gif && e.Kind == HistoryKind.Gif);
        Assert.Contains(all, e => e.FilePath == shot);

        var recordings = HistoryWindow.Shown(history.Entries, HistoryFilter.Recordings);
        Assert.Equal(new[] { gif, video }.Order(), recordings.Select(e => e.FilePath).Order());
        Assert.Equal([shot], HistoryWindow.Shown(history.Entries, HistoryFilter.Screenshots).Select(e => e.FilePath));
        Assert.True(AppController.IsRecordingEntry(recordings[0]));
    }

    [Fact]
    public void TheRecordItemSaysWhatItMakes()
    {
        Assert.Equal("Record Video", AppController.RecordTitle(MacRecordingFormat.MP4, recording: false));
        Assert.Equal("Record GIF", AppController.RecordTitle(MacRecordingFormat.GIF, recording: false));
        Assert.Equal("Stop recording", AppController.RecordTitle(MacRecordingFormat.GIF, recording: true));

        var video = AppController.BuildMenuState(new MacSettings(), recording: false).Items.Single(i => i.Id == "record-screen");
        Assert.Equal("Record Video", video.Title);
        Assert.Equal("Record Video", video.Short);
        Assert.Equal("MP4 video", video.Keys);
        var gif = AppController.BuildMenuState(new MacSettings { RecordingFormat = MacRecordingFormat.GIF }, recording: false).Items.Single(i => i.Id == "record-screen");
        Assert.Equal("Record GIF", gif.Title);
        Assert.Equal("Record GIF", gif.Short);
        Assert.Equal("GIF", gif.Keys);

        // With a shortcut, the Panel tile shows the shortcut under the name, so the name says it.
        var withKey = new MacSettings();
        withKey.Hotkeys["record-screen"] = new HotkeyCombo(0x12, HotkeyModifiers.Control | HotkeyModifiers.Option);
        Assert.NotNull(AppController.BuildMenuState(withKey, recording: false).Items.Single(i => i.Id == "record-screen").Key);
        var keyed = AppController.BuildMenuState(withKey, recording: false).Items.Single(i => i.Id == "record-screen");
        Assert.Equal("Record Video", keyed.Short);
        Assert.Equal("Stop", AppController.BuildMenuState(withKey, recording: true).Items.Single(i => i.Id == "record-screen").Short);
    }

    [Fact]
    public void AGifsSizeIsReadFromItsHeader()
    {
        using var home = new TempHome();
        var gif = Path.Combine(home.Root, "a.gif");
        File.WriteAllBytes(gif, [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 0x80, 0x02, 0xE0, 0x01, 0]);
        Assert.True(ImageFiles.TryReadGifSize(gif, out var width, out var height));
        Assert.Equal((640, 480), (width, height));
        File.WriteAllBytes(gif, [1, 2, 3]);
        Assert.False(ImageFiles.TryReadGifSize(gif, out _, out _));
    }

    [Fact]
    public void TheWindowGalleryOpensFromTheCommandLine()
    {
        var preview = LaunchCommand.Parse(["--preview", "settings:recording", "--size", "min", "--check-layout"]);
        Assert.Equal(LaunchAction.Preview, preview.Action);
        Assert.Equal("settings:recording", preview.Path);
        Assert.Equal("min", preview.Size);
        Assert.True(preview.CheckLayout);
        Assert.Null(LaunchCommand.Parse(["--history"]).Size);
    }
}
