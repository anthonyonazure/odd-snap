using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using OddSnap.Mac.Capture;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;

namespace OddSnap.Mac.UI;

/// <summary>
/// The card that appears in the corner after a capture, OddSnap's toast: a preview, what already
/// happened (copied, saved), and the next steps (copy, edit, save as, show in Finder). It never
/// takes focus from the app the person is working in, and it leaves on its own unless hovered.
/// </summary>
internal sealed class CaptureCardWindow : Window
{
    private const double CardWidth = 320;
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(7);

    private readonly AppController _controller;
    private CaptureOutput _output;
    private readonly DispatcherTimer _timer;
    private readonly TextBlock _status;
    private readonly Button _uploadButton;
    private readonly Button _linkButton;
    private bool _busy;
    private readonly Border _content;
    private string? _link;

    public CaptureCardWindow(AppController controller, CaptureOutput output, AfterCaptureAction afterCapture, string? uploadTarget)
    {
        _controller = controller;
        _output = output;

        Title = "OddSnap capture";
        Width = CardWidth;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SystemDecorations = SystemDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        var preview = new Image
        {
            Source = Ui.LoadBitmap(output.Png, decodeWidth: Math.Min(output.Width, 640)),
            Stretch = Stretch.Uniform,
            Height = 162,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(preview, "Open in the editor");
        preview.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(preview).Properties.IsLeftButtonPressed)
                Edit();
        };

        _status = Ui.Caption(StatusText(output, afterCapture));

        var close = new Button { Content = "✕", Padding = new Thickness(6, 2), Background = Brushes.Transparent };
        Avalonia.Automation.AutomationProperties.SetName(close, "Close");
        close.Click += (_, _) => Close();

        var header = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(new TextBlock { Text = $"{output.Width} × {output.Height}", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold });

        var buttons = new UniformGrid { Columns = 4, Margin = new Thickness(0, 4, 0, 0) };
        buttons.Children.Add(Small("Copy", Copy));
        buttons.Children.Add(Small("Edit", Edit));
        buttons.Children.Add(Small("Save As…", () => _ = SaveAsAsync()));
        buttons.Children.Add(Small("Finder", () => MacShell.RevealInFinder(_output.FilePath)));

        // Second row: upload, when a destination is set up, and the link once it exists.
        _uploadButton = Small(uploadTarget is null ? "Upload" : $"Upload to {uploadTarget}", () => _ = _controller.UploadAsync(_output, this));
        _uploadButton.IsVisible = uploadTarget is not null;
        _linkButton = Small("Open Link", () =>
        {
            // The link comes from the upload host's reply, so it is opened only if it is a web link.
            if (AppController.IsWebLink(_link))
                MacShell.Open(_link!);
        });
        _linkButton.IsVisible = false;
        // Tools that work on this capture, as on the Windows card's extra actions.
        var more = Small(L.T("More") + "…", () => { });
        var flyout = new MenuFlyout();
        void Add(string header, Action run)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) =>
            {
                run();
                Close();
            };
            flyout.Items.Add(item);
        }

        Add(L.T("OCR"), () => _ = _controller.RecognizeTextInFileAsync(_output.FilePath));
        Add(L.T("Sticker"), () => _ = _controller.MakeStickerAsync(_output.FilePath));
        Add(L.T("Upscale"), () => _ = _controller.UpscaleAsync(_output.FilePath));
        Add(string.Format(L.T("Ask {0}"), OddSnap.Services.UploadService.GetAiChatProviderName(_controller.Settings.ImageUploadSettings.AiChatProvider)),
            () => _ = _controller.AskAiAsync(_output));
        more.Flyout = flyout;
        more.Click += (_, _) =>
        {
            _timer?.Stop();
            flyout.ShowAt(more);
        };

        var second = new UniformGrid { Columns = 2 };
        second.Children.Add(more);
        second.Children.Add(_uploadButton);
        second.Children.Add(_linkButton);

        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)),
            Child = new StackPanel { Spacing = 6, Children = { header, preview, _status, buttons, second } },
        };
        border.Bind(Border.BackgroundProperty, border.GetResourceObservable("SystemRegionBrush"));
        Content = border;
        _content = border;

        _timer = new DispatcherTimer { Interval = Lifetime };
        _timer.Tick += (_, _) => Close();
        PointerEntered += (_, _) => _timer.Stop();
        PointerExited += (_, _) =>
        {
            if (!_busy)
                _timer.Start();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close();
        };
        Closed += (_, _) => _timer.Stop();
    }

    /// <summary>Shows the card in the bottom-right corner of the main display, as tall as its content.</summary>
    public void ShowNear()
    {
        _content.Measure(new Size(CardWidth, double.PositiveInfinity));
        Height = Math.Ceiling(Math.Max(120, _content.DesiredSize.Height));
        var screen = Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen is not null)
        {
            Position = CornerPosition(screen.WorkingArea, screen.Scaling, CardWidth, Height);
            MacLog.Info("card", $"Working area {screen.WorkingArea}, scale {screen.Scaling}, card at {Position}.");
        }

        Show();
        _timer.Start();
    }

    /// <summary>The top-left pixel for a card of the given size in points, 16 points in from the corner.</summary>
    internal static PixelPoint CornerPosition(PixelRect workingArea, double scale, double width, double height)
    {
        var margin = (int)Math.Round(16 * scale);
        return new PixelPoint(
            workingArea.Right - (int)Math.Round(width * scale) - margin,
            workingArea.Bottom - (int)Math.Round(height * scale) - margin);
    }

    // ── Upload progress, driven by AppController.UploadAsync ───────────────────────

    public void ShowUploading(string target)
    {
        _busy = true;
        _timer.Stop();
        _uploadButton.IsEnabled = false;
        _status.Text = $"Uploading to {target}…";
    }

    public void ShowUploaded(string url, bool copied)
    {
        _busy = false;
        _link = url;
        var host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "link";
        _status.Text = copied ? $"Uploaded. Link copied · {host}" : $"Uploaded to {host}.";
        _uploadButton.IsVisible = false;
        _linkButton.IsVisible = true;
        _timer.Start();
    }

    public void ShowUploadFailed(string message)
    {
        _busy = false;
        _status.Text = message;
        _uploadButton.IsEnabled = true;
        _timer.Interval = Lifetime * 2;
        _timer.Start();
    }

    internal static string StatusText(CaptureOutput output, AfterCaptureAction afterCapture)
    {
        var parts = new List<string>();
        if (output.Copied)
            parts.Add("Copied to the clipboard");
        else if (afterCapture == AfterCaptureAction.PreviewOnly)
            parts.Add("Not copied (preview only)");
        if (output.SavedToFolder)
            parts.Add($"saved as {Path.GetFileName(output.FilePath)}");
        if (parts.Count == 0)
            return "Captured";
        var text = string.Join(", ", parts);
        return char.ToUpperInvariant(text[0]) + text[1..] + ".";
    }

    private static Button Small(string text, Action onClick)
    {
        var button = Ui.Button(text, onClick);
        button.MinWidth = 0;
        button.Padding = new Thickness(4, 4);
        button.Margin = new Thickness(2, 0);
        button.FontSize = 12;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        return button;
    }

    private void Copy()
    {
        var ok = _controller.CopyToClipboard(_output.Png);
        _status.Text = ok ? "Copied to the clipboard." : "The clipboard refused the image.";
        _output = _output with { Copied = ok || _output.Copied };
    }

    private void Edit()
    {
        _controller.OpenEditor(_output);
        Close();
    }

    private async Task SaveAsAsync()
    {
        _timer.Stop();
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Screenshot",
            SuggestedFileName = Path.GetFileNameWithoutExtension(_output.FilePath) + ".png",
            DefaultExtension = "png",
            FileTypeChoices =
            [
                new FilePickerFileType("PNG image") { Patterns = ["*.png"] },
                new FilePickerFileType("JPEG image") { Patterns = ["*.jpg", "*.jpeg"] },
            ],
        });
        var path = file?.TryGetLocalPath();
        if (path is null)
        {
            _timer.Start();
            return;
        }

        try
        {
            var format = path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                ? MacImageFormat.Jpeg
                : MacImageFormat.Png;
            ImageFiles.Write(_output.Png, path, format, _controller.Settings.JpegQuality);
            _status.Text = $"Saved as {Path.GetFileName(path)}.";
        }
        catch (Exception ex)
        {
            MacLog.Error("save-as", ex, "Save As failed.");
            _status.Text = "That file couldn't be saved.";
        }

        _timer.Start();
    }
}
