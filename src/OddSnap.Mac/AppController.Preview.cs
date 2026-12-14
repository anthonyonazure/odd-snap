using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OddSnap.Mac.Capture;
using OddSnap.Mac.UI;

namespace OddSnap.Mac;

/// <summary>
/// A gallery of OddSnap's windows for checks and pictures (--preview NAME [--size min|large]
/// [--check-layout]). It opens windows nothing else reaches on demand (the permission and update
/// dialogs, the questions, the cards) with realistic, long text, and can lay a window out at its
/// smallest size and report anything that runs past its edge.
/// </summary>
internal sealed partial class AppController
{
    internal const string LongSample =
        "This is the longest message OddSnap shows here, written out in full so a check can see that it wraps inside the window instead of running off the edge.";

    private void ShowPreview(string name, string? size, bool checkLayout)
    {
        var parts = name.Split(':', 2);
        Window? window = parts[0] switch
        {
            "settings" => ShowSettings(parts.Length > 1 ? parts[1] : null),
            "history" => ShowHistoryWindow(),
            "about" => ShowAboutWindow(),
            "notice" => NoticeWindow.ShowWindow("Couldn't save to the Keychain", LongSample),
            "nosubject" => NoticeWindow.ShowWindow(L.T("No clear subject found"),
                L.T("Stickers cut out one main object, such as a person, a pet or a product. Landscapes, pages of text and busy scenes usually don't have one. Select closer around the object, or make a sticker of the whole picture."),
                L.T("Sticker of Whole Picture"), () => { }),
            "permission" => ShowPermissionPreview(),
            "update" => ShowUpdatePreview(),
            "ocr" => ShowOcrPreview(),
            "toast" => ToastWindow.ShowWindow(L.T("Recording saved"), "2026-12-07-14-25-13-4fbe.mp4 · 0:08", null, L.T("Show in Finder"), () => { }, L.T("Open"), () => { }),
            "recordbar" => ShowRecordingBarPreview(),
            "editor" => LatestEntry(Services.HistoryKindFilter.Image) is { } image && LoadExisting(image) is { } output ? OpenEditorWindow(output) : null,
            "recordcard" => _history.Entries.FirstOrDefault(e => e.Kind == OddSnap.Services.HistoryKind.Video && File.Exists(e.FilePath)) is { } video
                ? ShowRecordingCard(video.FilePath, 8, video.Width, video.Height, onClipboard: false)
                : null,
            "card" => LatestEntry(Services.HistoryKindFilter.Image) is { } shot && LoadExisting(shot) is { } capture ? ShowCardWindow(capture) : null,
            "destination" => ShowDestinationPreview(parts.Length > 1 ? parts[1] : null),
            _ => null,
        };
        if (window is null)
        {
            MacLog.Warn("preview", $"No preview called {name}.");
            return;
        }

        if (size is "min" or "large")
            Dispatcher.UIThread.Post(() => SizeForPreview(window, size), DispatcherPriority.Background);
        if (checkLayout)
            DispatcherTimer.RunOnce(() => LogLayoutProblems(window, name, size ?? "default"), TimeSpan.FromSeconds(1.5));
    }

    /// <summary>--preview destination:KIND opens the editor for a new connection of that kind (or an existing one by name).</summary>
    private Window? ShowDestinationPreview(string? which)
    {
        var existing = FindConnection(which);
        var kind = Enum.TryParse<OddSnap.Services.Destinations.DestinationKind>(which, ignoreCase: true, out var parsed) ? parsed : OddSnap.Services.Destinations.DestinationKind.S3;
        var editor = existing is null
            ? new DestinationEditorWindow(this, OddSnap.Services.Destinations.DestinationCatalog.NewConnection(kind), isNew: true)
            : new DestinationEditorWindow(this, existing, isNew: false);
        Platform.MacShell.ActivateApp();
        editor.Show();
        return editor;
    }

    private static void SizeForPreview(Window window, string size)
    {
        if (!window.CanResize)
            return;
        if (size == "min")
        {
            window.Width = Math.Max(window.MinWidth, 1);
            window.Height = Math.Max(window.MinHeight, 1);
        }
        else
        {
            window.Width = Math.Max(window.Width * 1.45, 1100);
            window.Height = Math.Max(window.Height * 1.3, 800);
        }
    }

    /// <summary>
    /// Logs every visible control that ends past the right or bottom edge of the window's client
    /// area, and every one-line text that is cut short without an ellipsis.
    /// </summary>
    internal static int LogLayoutProblems(Window window, string name, string size)
    {
        var width = window.ClientSize.Width;
        var height = window.ClientSize.Height;
        var problems = 0;
        foreach (var visual in window.GetVisualDescendants().OfType<Control>())
        {
            if (!visual.IsEffectivelyVisible || visual.Bounds.Width <= 0)
                continue;
            // Inside a vertical scroller, content may run below the window; only width counts there.
            var scrolled = visual.FindAncestorOfType<ScrollContentPresenter>() is not null;
            if (!ReferenceEquals(visual.GetVisualRoot(), window))
                continue;
            // The far corner in window coordinates, so scaled content (icons in a Viewbox) measures true.
            var corner = visual.TranslatePoint(new Point(visual.Bounds.Width, visual.Bounds.Height), window);
            if (corner is null)
                continue;
            var right = corner.Value.X;
            var bottom = corner.Value.Y;
            var clippedText = visual is TextBlock { TextWrapping: Avalonia.Media.TextWrapping.NoWrap, TextTrimming: var trimming } text &&
                              trimming == Avalonia.Media.TextTrimming.None && text.DesiredSize.Width > text.Bounds.Width + 1;
            if (right > width + 1 || (!scrolled && bottom > height + 1) || clippedText)
            {
                problems++;
                var label = visual is TextBlock block ? $" \"{block.Text}\"" : visual is ContentControl { Content: string content } ? $" \"{content}\"" : "";
                MacLog.Warn("layout", $"{name} ({size}, {width:0}x{height:0}): {visual.GetType().Name}{label} ends at {right:0},{bottom:0}{(clippedText ? ", text cut short" : "")}.");
            }
        }

        MacLog.Info("layout", $"{name} ({size}, {width:0}x{height:0}): {problems} problem(s).");
        return problems;
    }

    /// <summary>The newest history file of a kind, for previews.</summary>
    private string? LatestEntry(Services.HistoryKindFilter kind) =>
        _history.Entries.FirstOrDefault(e => File.Exists(e.FilePath) && (kind == Services.HistoryKindFilter.Recording
            ? e.Kind == OddSnap.Services.HistoryKind.Video
            : e.Kind == OddSnap.Services.HistoryKind.Image))?.FilePath;

    private Window ShowPermissionPreview()
    {
        var window = new PermissionWindow(_permission, () => { });
        window.Show();
        return window;
    }

    private Window ShowUpdatePreview()
    {
        var release = new Services.MacRelease(new Version(0, 9, 2), "mac-v0.9.2", "OddSnap-0.9.2-macos-arm64.zip", "https://github.com/anthonyonazure/odd-snap/releases",
            "Three menu styles, signed updates, recordings in History and Save as GIF.\n\n" + LongSample, "https://github.com/anthonyonazure/odd-snap/releases", "");
        var window = new UpdateWindow(release, CurrentVersion, () => { }, () => { });
        window.Show();
        return window;
    }

    private Window ShowOcrPreview()
    {
        var window = new OcrResultWindow(this, "Recognized text appears here, ready to edit, copy or translate.\n\n" + LongSample);
        window.Show();
        return window;
    }

    private Window ShowRecordingBarPreview()
    {
        var bar = new RecordingBarWindow(() => { });
        bar.ShowAtTop();
        // No recording is running, so nothing would ever close it; the preview leaves on its own.
        DispatcherTimer.RunOnce(bar.Close, TimeSpan.FromSeconds(10));
        return bar;
    }
}
