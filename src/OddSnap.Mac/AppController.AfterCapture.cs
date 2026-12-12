using System.Text.Json;
using OddSnap.Mac.Capture;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using OddSnap.Mac.UI;

namespace OddSnap.Mac;

/// <summary>
/// What the card after a capture can do beyond copy, save and edit: pin it, share it, open it in
/// another app, take the same capture again, record the same area, or throw it away.
/// </summary>
internal sealed partial class AppController
{
    private readonly List<PinWindow> _pins = [];

    /// <summary>Floats the capture above other windows, where it was taken when known.</summary>
    public void PinCapture(CaptureOutput output)
    {
        var pin = new PinWindow(this, output);
        _pins.Add(pin);
        pin.Closed += (_, _) => _pins.Remove(pin);
        pin.ShowPinned();
        MacLog.Info("pin", $"Pinned a {output.Width} x {output.Height} capture.");
    }

    /// <summary>The Mac's Share menu for the file, at the pointer (AirDrop, Mail, Messages and the rest).</summary>
    public void ShareFile(string path) => SendFileMenu("share", path);

    /// <summary>A menu of apps that can open the file, at the pointer; the chosen one opens it.</summary>
    public void OpenWith(string path) => SendFileMenu("open-with", path);

    private void SendFileMenu(string type, string path)
    {
        if (!File.Exists(path))
        {
            NoticeWindow.Show(L.T("The file is gone"), "The capture's file is no longer where OddSnap saved it.");
            return;
        }

        if (_menuBar is null)
        {
            // Without the helper there is no native menu; the default app is the next best thing.
            if (type == "open-with")
                MacShell.Open(path);
            else
                MacShell.RevealInFinder(path);
            return;
        }

        _menuBar.Send(JsonSerializer.Serialize(new { type, path }, MenuJson));
    }

    /// <summary>Copies the file itself, to paste into Finder, Mail or a chat.</summary>
    public bool CopyCaptureFile(string path) => File.Exists(path) && CopyFile(path);

    /// <summary>Takes the same capture again: the same area, the window at the same place, the full screen, or the same scrolling area.</summary>
    public Task CaptureAgainAsync(CaptureOutput output)
    {
        MacLog.Info("capture", $"Capture Again: {output.Source?.ToString() ?? "area"}.");
        switch (output.Source)
        {
            case CaptureSource.FullScreen:
                return CaptureAsync(CaptureKind.FullScreen);
            case CaptureSource.Window when output.Area is { } window:
                _pendingScript = window.WindowScript;
                return CaptureAsync(CaptureKind.Window);
            case CaptureSource.Scrolling when output.Area is { } scrolled:
                _pendingScript = scrolled.RectScript;
                return ScrollingCaptureAsync();
            case CaptureSource.Scrolling:
                return ScrollingCaptureAsync();
            default:
                // An area (or a file opened later, with no place): the same area when known, else a fresh selection.
                _pendingScript = output.Area?.RectScript;
                return CaptureAsync(output.Source == CaptureSource.Window ? CaptureKind.Window : CaptureKind.Area);
        }
    }

    /// <summary>Starts a screen recording of the capture's area, or asks for an area when it has none.</summary>
    public Task RecordAreaAsync(CaptureOutput output)
    {
        if (_recording is not null)
        {
            ToastWindow.Show(L.T("Already recording"), L.T("Stop the current recording first."));
            return Task.CompletedTask;
        }

        _pendingScript = output.Area?.RectScript;
        return ToggleRecordingAsync();
    }

    /// <summary>Moves the capture's file to the Trash and takes it out of History. False when the file stayed.</summary>
    public bool DiscardCapture(CaptureOutput output)
    {
        var entry = output.HistoryEntry ?? _history.Entries.FirstOrDefault(e => e.FilePath == output.FilePath);
        var removed = entry is not null
            ? _history.Remove(entry, deleteFile: true)
            : !File.Exists(output.FilePath) || MacShell.MoveToTrash(output.FilePath);
        MacLog.Info("capture", removed ? "Moved a capture to the Trash from its card." : "Could not move a capture to the Trash.");
        return removed;
    }
}
