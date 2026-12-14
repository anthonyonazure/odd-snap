using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;

namespace OddSnap.Mac.UI;

/// <summary>
/// The card that appears after a recording stops, beside the capture card's place: the first
/// frame with a play button, the length, and Play, Save as GIF (for a video), Show in Finder and
/// Copy. It follows the menu style like the capture card does.
/// </summary>
internal sealed class RecordingCardWindow : Window, IUploadProgressView
{
    private const double CardWidth = 320;
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(12);

    private readonly AppController _controller;
    private readonly string _path;
    private readonly DispatcherTimer _timer;
    private readonly TextBlock _status;
    private readonly Border _content;
    private readonly int _width;
    private readonly int _height;
    private bool _busy;
    private Control? _uploadButton;
    private Func<Task>? _uploadClick;

    public RecordingCardWindow(AppController controller, string path, double seconds, int width, int height, bool onClipboard)
    {
        _controller = controller;
        _path = path;
        _width = width;
        _height = height;
        var style = controller.Settings.MenuStyle;
        var isGif = Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase);

        Title = "OddSnap recording";
        Width = CardWidth;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SystemDecorations = SystemDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        var preview = new Image { Stretch = Stretch.Uniform, Height = 150 };
        var play = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(22),
            Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3, 0, 0, 0),
                Child = Ui.Symbol(controller.SymbolPath("play"), 18, fixedBrush: Brushes.White),
            },
        };
        var picture = Ui.Themed(new Border
        {
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Height = 150,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new Grid { Children = { preview, play } },
        }, Border.BackgroundProperty, "OsCanvasBrush");
        ToolTip.SetTip(picture, L.T("Play"));
        picture.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(picture).Properties.IsLeftButtonPressed)
                Play();
        };
        _ = LoadPreviewAsync(preview, isGif);

        var close = new Button { Content = "✕", FontSize = 11, Padding = new Thickness(6, 2), MinHeight = 0, MinWidth = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        Avalonia.Automation.AutomationProperties.SetName(close, "Close");
        close.Click += (_, _) => Close();
        var header = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var kind = isGif ? "GIF" : L.T("Video");
        header.Children.Add(new TextBlock
        {
            Text = $"{L.T("Recording saved")} · {kind} · {AppController.FormatDuration(seconds)}",
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var size = width > 0 && height > 0 ? $" · {width} × {height}" : "";
        _status = Ui.Caption($"{Path.GetFileName(path)}{size}." + (onClipboard ? " " + L.T("The file is on the clipboard.") : ""));

        var actions = new List<(string Id, string Title, string Short, Action Run)> { ("play", L.T("Play"), L.T("Play"), Play) };
        if (!isGif)
            actions.Add(("gif", L.T("Save as GIF"), L.T("Save as GIF"), () => _ = SaveAsGifAsync()));
        actions.Add(("finder", L.T("Show in Finder"), L.T("Finder"), () => MacShell.RevealInFinder(_path)));
        actions.Add(("copy", L.T("Copy"), L.T("Copy"), Copy));
        // Recordings go to cloud destinations (the single upload setting is for images).
        if (controller.Connections.Count > 0)
        {
            _uploadClick = ChooseAndUploadAsync;
            actions.Add(("upload", L.T("Upload"), L.T("Upload"), () => _ = _uploadClick!()));
        }

        Control buttons;
        if (style == MacMenuStyle.Menu)
        {
            var grid = new UniformGrid { Columns = actions.Count };
            foreach (var action in actions)
            {
                var button = Ui.Button(action.Short, action.Run);
                button.MinWidth = 0;
                button.Margin = new Thickness(2, 0);
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.Padding = new Thickness(4, 3);
                if (action.Id == "gif")
                    button.Classes.Add("accent");
                if (action.Id == "upload")
                    _uploadButton = button;
                grid.Children.Add(button);
            }

            buttons = grid;
        }
        else
        {
            var grid = new UniformGrid { Columns = actions.Count, Margin = new Thickness(-2, 0) };
            foreach (var action in actions)
            {
                var tile = new Button
                {
                    Content = new StackPanel
                    {
                        Spacing = 3,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Children =
                        {
                            Ui.Symbol(controller.SymbolPath(action.Id), 17),
                            new TextBlock { Text = action.Short, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                        },
                    },
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    Padding = new Thickness(2, 7),
                    Margin = new Thickness(2),
                    CornerRadius = new CornerRadius(9),
                };
                ToolTip.SetTip(tile, action.Title);
                Avalonia.Automation.AutomationProperties.SetName(tile, action.Title);
                tile.Click += (_, _) => action.Run();
                if (action.Id == "upload")
                    _uploadButton = tile;
                grid.Children.Add(tile);
            }

            buttons = grid;
        }

        var border = Ui.Themed(new Border
        {
            CornerRadius = new CornerRadius(style == MacMenuStyle.Menu ? 10 : 16),
            Padding = new Thickness(12),
            BorderThickness = new Thickness(0.5),
            Child = new StackPanel { Spacing = 8, Children = { header, picture, _status, buttons } },
        }, Border.BackgroundProperty, "OsGroupBrush");
        Ui.Themed(border, Border.BorderBrushProperty, "OsGroupBorderBrush");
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

    public void ShowNear()
    {
        _content.Measure(new Size(CardWidth, double.PositiveInfinity));
        Height = Math.Ceiling(Math.Max(120, _content.DesiredSize.Height));
        var screen = Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen is not null)
            Position = CaptureCardWindow.CornerPosition(screen.WorkingArea, screen.Scaling, CardWidth, Height);
        Show();
        _timer.Start();
    }

    private async Task LoadPreviewAsync(Image preview, bool isGif)
    {
        try
        {
            string? source = isGif ? _path : (await _controller.RecordingThumbnailAsync(_path)).Path;
            if (source is null)
                return;
            await using var stream = File.OpenRead(source);
            preview.Source = Bitmap.DecodeToWidth(stream, 600, BitmapInterpolationMode.MediumQuality);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            MacLog.Warn("card", $"No preview for the recording: {ex.Message}");
        }
    }

    // ── Uploads to cloud destinations ──────────────────────────────────────────

    public bool IsOpen => IsVisible;

    private async Task ChooseAndUploadAsync()
    {
        var connections = _controller.Connections;
        string? chosen = connections.Count == 1 ? connections[0].Id : null;
        if (chosen is null && _uploadButton is not null)
        {
            _timer.Stop();
            var scale = Screens.ScreenFromVisual(_uploadButton)?.Scaling ?? 1;
            var corner = _uploadButton.PointToScreen(new Point(0, _uploadButton.Bounds.Height + 4));
            chosen = await _controller.PopupMenuAsync(connections.Select(c => (c.Id, string.Format(L.T("Upload to {0}"), c.DisplayName))).ToList(), new Point(corner.X / scale, corner.Y / scale));
        }

        var connection = connections.FirstOrDefault(c => c.Id == chosen);
        if (connection is null)
        {
            if (IsVisible && !_busy)
                _timer.Start();
            return;
        }

        await _controller.SendAsync(connection.Clone(), _path, new OddSnap.Services.Destinations.DestinationCaptureInfo(_width, _height), this);
    }

    public void ShowUploading(string target, double? fraction)
    {
        _busy = true;
        _timer.Stop();
        if (_uploadButton is not null)
            _uploadButton.IsEnabled = false;
        _status.Text = fraction is { } f && f > 0
            ? string.Format(L.T("Uploading to {0}… {1}%"), target, (int)(f * 100))
            : string.Format(L.T("Uploading to {0}…"), target);
    }

    public void ShowUploaded(string target, string? link, bool copied, string? note)
    {
        _busy = false;
        _uploadClick = ChooseAndUploadAsync;
        if (_uploadButton is not null)
            _uploadButton.IsEnabled = true;
        _status.Text = (link is not null && copied ? string.Format(L.T("Uploaded to {0}. Link copied."), target) : string.Format(L.T("Uploaded to {0}."), target))
            + (note is null ? "" : " " + note);
        _timer.Start();
    }

    public void ShowUploadFailed(string message, Action? retry)
    {
        _busy = false;
        if (_uploadButton is not null)
            _uploadButton.IsEnabled = true;
        _status.Text = retry is null ? message : message + " " + L.T("Press Upload to try again.");
        if (retry is not null)
        {
            _uploadClick = () =>
            {
                _uploadClick = ChooseAndUploadAsync;
                retry();
                return Task.CompletedTask;
            };
        }

        _timer.Interval = Lifetime * 2;
        _timer.Start();
    }

    private void Play()
    {
        _controller.PlayRecording(_path);
        Close();
    }

    private void Copy() =>
        _status.Text = _controller.CopyFile(_path) ? L.T("The file is on the clipboard, ready to paste.") : L.T("The clipboard refused the file.");

    private async Task SaveAsGifAsync()
    {
        _busy = true;
        _timer.Stop();
        _status.Text = L.T("Making the GIF…");
        var gif = await _controller.SaveRecordingAsGifAsync(_path);
        _busy = false;
        if (gif is null)
        {
            _status.Text = L.T("No GIF was made. The video is unchanged.");
            _timer.Start();
            return;
        }

        Close();
    }
}
