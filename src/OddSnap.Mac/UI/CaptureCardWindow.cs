using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using OddSnap.Mac.Capture;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;

namespace OddSnap.Mac.UI;

/// <summary>
/// The card that appears after a capture (just under it, or in the corner), OddSnap's toast: a preview, what already
/// happened (copied, saved), and the next steps. It never takes focus from the app the person is
/// working in, and it leaves on its own unless hovered. Its layout follows the menu style: Menu
/// (buttons, with More opening a native menu), Panel (every action as a tile) or Icon bar (the
/// picture with a strip of icons).
/// </summary>
internal sealed class CaptureCardWindow : Window, IUploadProgressView
{
    private const double CardWidth = 320;

    /// <summary>How far, in points, the pointer moves with the button down before a press on the picture becomes a drag.</summary>
    private const double DragThreshold = 4;

    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(7);

    /// <summary>One thing the card can do with the capture.</summary>
    private sealed record CardAction(string Id, string Title, string ShortTitle, Action Run);

    private readonly AppController _controller;
    private readonly MacMenuStyle _style;
    private CaptureOutput _output;
    private readonly DispatcherTimer _timer;
    private readonly CardDismissal _dismissal;
    private IDisposable? _pointerHold;
    private readonly TextBlock _status;
    private readonly Control _uploadButton;
    private readonly Control _linkButton;
    private readonly Border _content;
    private readonly Func<Task>? _openMore;
    private string? _link;
    private Func<Task> _uploadClick;
    private string _uploadTitle = "";

    public CaptureCardWindow(AppController controller, CaptureOutput output, AfterCaptureAction afterCapture, string? uploadTarget)
    {
        _timer = new DispatcherTimer { Interval = Lifetime };
        _dismissal = new CardDismissal(_timer.Stop, _timer.Start);
        _controller = controller;
        _output = output;
        _style = controller.Settings.MenuStyle;
        _status = Ui.Caption(StatusText(output, afterCapture));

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
        // A click opens the editor; dragging the picture out drops the file into another app
        // (Finder, Mail, a chat or a document), as the Mac's own screenshot thumbnail does.
        ToolTip.SetTip(preview, "Click to mark up, or drag into another app");
        Point? pressedAt = null;
        Task<IStorageFile?>? dragFile = null;
        preview.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(preview).Properties.IsLeftButtonPressed)
                return;
            pressedAt = e.GetPosition(preview);
            e.Pointer.Capture(preview);
            // Looked up on the press, so the drag can start as soon as the pointer moves.
            dragFile = File.Exists(_output.FilePath) ? StorageProvider.TryGetFileFromPathAsync(_output.FilePath) : null;
        };
        preview.PointerMoved += async (_, e) =>
        {
            if (pressedAt is not { } start || !e.GetCurrentPoint(preview).Properties.IsLeftButtonPressed)
                return;
            var now = e.GetPosition(preview);
            if (Math.Abs(now.X - start.X) < DragThreshold && Math.Abs(now.Y - start.Y) < DragThreshold)
                return;
            pressedAt = null;
            try { await DragOutAsync(e, dragFile); }
            catch (Exception ex)
            {
                MacLog.Error("card", ex, "Could not drag the capture.");
                _status.Text = "The capture could not be dragged. Try again.";
            }
            finally { ReleasePointerHold(); }
        };
        preview.PointerReleased += (_, e) =>
        {
            if (pressedAt is null || e.InitialPressMouseButton != MouseButton.Left)
                return;
            pressedAt = null;
            e.Pointer.Capture(null);
            Edit();
        };


        var close = new Button { Content = "✕", Padding = new Thickness(6, 2), Background = Brushes.Transparent };
        Avalonia.Automation.AutomationProperties.SetName(close, "Close");
        close.Click += (_, _) => Close();
        var header = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(new TextBlock { Text = $"{output.Width} × {output.Height}", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold });

        // The same actions in every layout, from AfterCaptureActions less the ones hidden in
        // Settings; tools that hand the capture on close the card.
        var visible = AfterCaptureActions.Visible(_controller.Settings.HiddenCardActions, _controller.Settings.ImageUploadSettings.AiChatProvider);
        var basics = visible.Where(a => a.Group == AfterCaptureGroup.Basic).Select(ToCardAction).ToList();
        var toolInfos = visible.Where(a => a.Group != AfterCaptureGroup.Basic).ToList();
        var tools = toolInfos.Select(ToCardAction).ToList();
        // The More menu, with a line between groups (tools, passing it on, capturing again).
        var moreItems = new List<(string Id, string Title)>();
        for (var i = 0; i < tools.Count; i++)
        {
            if (i > 0 && toolInfos[i].Group != toolInfos[i - 1].Group)
                moreItems.Add(("-", "-"));
            moreItems.Add((tools[i].Id, tools[i].Title));
        }
        // One place to send it: Upload goes straight there. Several (the upload setting and cloud
        // destinations): Upload asks which. After a failure the same button retries.
        _uploadClick = ChooseAndUploadAsync;
        var upload = new CardAction("upload", string.IsNullOrEmpty(uploadTarget) ? L.T("Upload") + "…" : $"{L.T("Upload")} to {uploadTarget}", L.T("Upload"),
            () => _ = _uploadClick());
        _uploadTitle = upload.Title;
        var link = new CardAction("link", L.T("Open Link"), L.T("Link"), () =>
        {
            // The link comes from the upload host's reply, so it is opened only if it is a web link.
            if (AppController.IsWebLink(_link))
                MacShell.Open(_link!);
        });

        StackPanel body;
        switch (_style)
        {
            case MacMenuStyle.IconBar:
                {
                    // C: the picture with a strip of icons over its foot, wrapping onto a second
                    // row when there are more icons than fit across.
                    var strip = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = CardWidth - 44 };
                    foreach (var action in basics)
                        strip.Children.Add(IconButton(action));
                    if (basics.Count > 0 && tools.Count > 0)
                        strip.Children.Add(Divider());
                    foreach (var action in tools)
                        strip.Children.Add(IconButton(action));
                    _uploadButton = IconButton(upload);
                    _linkButton = IconButton(link);
                    strip.Children.Add(_uploadButton);
                    strip.Children.Add(_linkButton);
                    var pill = new Border
                    {
                        CornerRadius = new CornerRadius(17),
                        Padding = new Thickness(6, 2),
                        Margin = new Thickness(0, 0, 0, 8),
                        VerticalAlignment = VerticalAlignment.Bottom,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Background = new SolidColorBrush(IsDark() ? Color.FromArgb(225, 40, 40, 42) : Color.FromArgb(230, 248, 248, 250)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(50, 128, 128, 128)),
                        BorderThickness = new Thickness(1),
                        Child = strip,
                    };
                    var picture = new Grid { Children = { preview, pill } };
                    body = new StackPanel { Spacing = 6, Children = { header, picture, _status } };
                    break;
                }

            case MacMenuStyle.Menu:
                {
                    // A: buttons, with the tools behind a native More menu.
                    var row = new UniformGrid { Columns = Math.Clamp(basics.Count, 1, 4), Margin = new Thickness(0, 4, 0, 0) };
                    foreach (var action in basics)
                        row.Children.Add(Small(action.Id == "finder" ? "Finder" : action.Title, action.Run));
                    row.IsVisible = basics.Count > 0;
                    _uploadButton = Small(upload.Title, upload.Run);
                    _linkButton = Small(link.Title, link.Run);
                    var more = Small(L.T("More") + "…", () => { });
                    more.IsVisible = tools.Count > 0;
                    var flyout = new MenuFlyout();
                    foreach (var (id, title) in moreItems)
                    {
                        if (id == "-")
                        {
                            flyout.Items.Add(new Separator());
                            continue;
                        }

                        var item = new MenuItem { Header = title };
                        var action = tools.First(t => t.Id == id);
                        item.Click += (_, _) => action.Run();
                        flyout.Items.Add(item);
                    }

                    _openMore = async () =>
                    {
                        using var interaction = _dismissal.Hold();
                        try
                        {
                            var scale = Screens.ScreenFromVisual(more)?.Scaling ?? 1;
                            var corner = more.PointToScreen(new Point(0, more.Bounds.Height + 4));
                            var chosen = await _controller.PopupMenuAsync(moreItems, new Point(corner.X / scale, corner.Y / scale));
                            if (chosen is not null)
                                tools.FirstOrDefault(t => t.Id == chosen)?.Run();
                            else if (!_controller.NativeMenusAvailable)
                                ShowFlyout(flyout, more);
                        }
                        catch (Exception ex)
                        {
                            MacLog.Error("card", ex, "Could not open the capture menu.");
                            _status.Text = "The menu could not be opened. Try again.";
                        }
                    };
                    more.Click += (_, _) => _ = _openMore();
                    var second = new UniformGrid { Columns = 2 };
                    second.Children.Add(more);
                    second.Children.Add(_uploadButton);
                    second.Children.Add(_linkButton);
                    body = new StackPanel { Spacing = 6, Children = { header, preview, _status, row, second } };
                    break;
                }

            default:
                {
                    // B: every action as a tile, nothing hidden.
                    var grid = new UniformGrid { Columns = 4, Margin = new Thickness(-2, 2) };
                    foreach (var action in basics.Concat(tools))
                        grid.Children.Add(Tile(action));
                    _uploadButton = Tile(upload, wide: true);
                    _linkButton = Tile(link, wide: true);
                    var extra = new UniformGrid { Columns = 2, Margin = new Thickness(-2, 0) };
                    extra.Children.Add(_uploadButton);
                    extra.Children.Add(_linkButton);
                    body = new StackPanel { Spacing = 6, Children = { header, preview, _status, grid, extra } };
                    break;
                }
        }

        _uploadButton.IsVisible = uploadTarget is not null;
        _linkButton.IsVisible = false;

        var border = new Border
        {
            CornerRadius = new CornerRadius(_style == MacMenuStyle.Menu ? 10 : 16),
            Padding = new Thickness(_style == MacMenuStyle.Menu ? 10 : 12),
            BorderThickness = new Thickness(0.5),
            Child = body,
        };
        border.Bind(Border.BackgroundProperty, border.GetResourceObservable("OsGroupBrush"));
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("OsGroupBorderBrush"));
        Content = border;
        _content = border;

        _timer.Tick += (_, _) => { if (_dismissal.CanDismiss) Close(); };
        PointerEntered += (_, _) => _dismissal.Hover(true);
        PointerExited += (_, _) => _dismissal.Hover(false);
        AddHandler(PointerPressedEvent, (_, _) =>
        {
            _pointerHold?.Dispose();
            _pointerHold = _dismissal.Hold();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, _) => ReleasePointerHold(), Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        PointerCaptureLost += (_, _) => ReleasePointerHold();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closed += (_, _) => { _dismissal.Close(); ReleasePointerHold(); };
    }

    private void ReleasePointerHold()
    {
        _pointerHold?.Dispose();
        _pointerHold = null;
    }

    private void ShowFlyout(MenuFlyout flyout, Control target)
    {
        var hold = _dismissal.Hold();
        void Closed(object? sender, EventArgs args) { flyout.Closed -= Closed; hold.Dispose(); }
        flyout.Closed += Closed;
        try { flyout.ShowAt(target); }
        catch { flyout.Closed -= Closed; hold.Dispose(); throw; }
    }

    /// <summary>
    /// Drags the capture's file out of the card. The card stays while the drag is under way and
    /// leaves on its usual timer afterwards.
    /// </summary>
    private async Task DragOutAsync(PointerEventArgs trigger, Task<IStorageFile?>? lookup)
    {
        using var interaction = _dismissal.Hold();
        var file = lookup is null ? null : await lookup;
        if (file is null)
        {
            _status.Text = "The file is no longer where OddSnap saved it.";
            return;
        }

        var item = new DataTransferItem();
        item.SetFile(file);
        var transfer = new DataTransfer();
        transfer.Add(item);
        try
        {
            var effect = await DragDrop.DoDragDropAsync(trigger, transfer, DragDropEffects.Copy);
            MacLog.Info("card", effect == DragDropEffects.None ? "Dragged the capture out; not dropped anywhere." : "Dragged the capture out as a file.");
            if (effect != DragDropEffects.None)
                _status.Text = "Dropped as a file.";
        }
        finally
        {
            ReleasePointerHold();
        }
    }

    /// <summary>A tool that hands the capture on: start it, then close the card.</summary>
    private Action Handing(Action start) => () =>
    {
        start();
        Close();
    };

    /// <summary>What each action in <see cref="AfterCaptureActions"/> does on this card.</summary>
    private CardAction ToCardAction(AfterCaptureActionInfo info)
    {
        var path = _output.FilePath;
        Action run = info.Id switch
        {
            "copy" => Copy,
            "save" => () => _ = SaveAsAsync(),
            "edit" => Edit,
            "finder" => () => MacShell.RevealInFinder(_output.FilePath),
            "recognize-text" => Handing(() => _ = _controller.RecognizeTextInFileAsync(path)),
            "translate" => Handing(() => _ = _controller.RecognizeTextInFileAsync(path, translate: true)),
            "scan-code" => Handing(() => _ = _controller.ScanCodesInFileAsync(path)),
            "pin" => Handing(() => _controller.PinCapture(_output)),
            "sticker" => Handing(() => _ = _controller.MakeStickerAsync(path)),
            "upscale" => Handing(() => _ = _controller.UpscaleAsync(path)),
            "visual-search" => Handing(() => _controller.VisualSearch(_output)),
            "ask-ai" => Handing(() => _controller.AskAi(_output)),
            "share" => Handing(() => _controller.ShareFile(path)),
            "open-with" => Handing(() => _controller.OpenWith(path)),
            "copy-file" => () => _status.Text = _controller.CopyCaptureFile(path)
                ? "File copied. Paste it into Finder, Mail or a chat."
                : "The file couldn't be copied.",
            "capture-again" => Handing(() => _ = _controller.CaptureAgainAsync(_output)),
            "record-area" => Handing(() => _ = _controller.RecordAreaAsync(_output)),
            "discard" => Discard,
            _ => Ignore,
        };
        var title = info.Id == "ask-ai"
            ? string.Format(L.T("Ask {0}"), OddSnap.Services.UploadService.GetAiChatProviderName(_controller.Settings.ImageUploadSettings.AiChatProvider))
            : L.T(info.Title);
        return new CardAction(info.Id, title, L.T(info.ShortTitle), () =>
        {
            MacLog.Info("card", $"Action {info.Id}.");
            run();
        });
    }

    /// <summary>For an action id this card doesn't know: does nothing.</summary>
    private static void Ignore()
    {
    }

    private void Discard()
    {
        if (_controller.DiscardCapture(_output))
            Close();
        else
            _status.Text = "The file couldn't be moved to the Trash.";
    }

    /// <summary>Opens the More menu (Menu style only), for --card file --more.</summary>
    public void OpenMore() => _ = _openMore?.Invoke();

    /// <summary>
    /// Shows the card just under the capture (or above it when there is no room below), as set in
    /// Settings, or else in the bottom-right corner of the main display; as tall as its content.
    /// </summary>
    public void ShowNear()
    {
        _content.Measure(new Size(CardWidth, double.PositiveInfinity));
        Height = Math.Ceiling(Math.Max(120, _content.DesiredSize.Height));
        var screens = Screens.All.Select(s => new ScreenPlacement.ScreenInfo(s.Bounds, s.WorkingArea, s.Scaling)).ToList();
        if (_controller.Settings.CardPlacement == CardPlacement.UnderCapture && _output.Area is { } area
            && ScreenPlacement.UnderArea(area, screens, CardWidth, Height) is { } under)
        {
            Position = under;
            MacLog.Info("card", $"Under the capture at {Position}, style {_style}.");
            Show();
            _dismissal.Show(IsPointerOver);
            return;
        }

        var screen = Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen is not null)
        {
            Position = CornerPosition(screen.WorkingArea, screen.Scaling, CardWidth, Height);
            MacLog.Info("card", $"Working area {screen.WorkingArea}, scale {screen.Scaling}, card at {Position}, style {_style}.");
        }

        Show();
        _dismissal.Show(IsPointerOver);
    }

    /// <summary>The top-left pixel for a card of the given size in points, 16 points in from the corner.</summary>
    internal static PixelPoint CornerPosition(PixelRect workingArea, double scale, double width, double height)
    {
        var margin = (int)Math.Round(16 * scale);
        return new PixelPoint(
            workingArea.Right - (int)Math.Round(width * scale) - margin,
            workingArea.Bottom - (int)Math.Round(height * scale) - margin);
    }

    // ── Upload progress, driven by AppController.UploadAsync and SendAsync ─────────

    public bool IsOpen => IsVisible;

    private async Task ChooseAndUploadAsync()
    {
        using var interaction = _dismissal.Hold();
        var choices = _controller.UploadChoices();
        if (choices.Count == 0)
            return;
        string? chosen;
        if (choices.Count == 1)
        {
            chosen = choices[0].Id;
        }
        else
        {
            var scale = Screens.ScreenFromVisual(_uploadButton)?.Scaling ?? 1;
            var corner = _uploadButton.PointToScreen(new Point(0, _uploadButton.Bounds.Height + 4));
            var items = choices.Select(c => (c.Id, string.Format(L.T("Upload to {0}"), c.Title))).ToList();
            chosen = await _controller.PopupMenuAsync(items, new Point(corner.X / scale, corner.Y / scale));
            if (chosen is null && !_controller.NativeMenusAvailable)
            {
                var flyout = new MenuFlyout();
                foreach (var (id, title) in items)
                {
                    var item = new MenuItem { Header = title };
                    item.Click += (_, _) => _ = _controller.UploadChoiceAsync(id, _output, this, this);
                    flyout.Items.Add(item);
                }

                ShowFlyout(flyout, _uploadButton);
                return;
            }

            if (chosen is null)
            {
                return;
            }
        }

        _ = _controller.UploadChoiceAsync(chosen, _output, this, this);
    }

    /// <summary>Renames the Upload button (it says "Retry upload" after a failure), whatever the card style.</summary>
    private void SetUploadTitle(string title)
    {
        ToolTip.SetTip(_uploadButton, title);
        Avalonia.Automation.AutomationProperties.SetName(_uploadButton, title);
        if (_uploadButton is Button { Content: string })
            ((Button)_uploadButton).Content = title;
        else if (_uploadButton is Button { Content: Panel panel } && panel.Children.OfType<TextBlock>().FirstOrDefault() is { } text)
            text.Text = title;
    }

    public void ShowUploading(string target, double? fraction)
    {
        _uploadButton.IsEnabled = false;
        _status.Text = fraction is { } f && f > 0
            ? string.Format(L.T("Uploading to {0}… {1}%"), target, (int)(f * 100))
            : string.Format(L.T("Uploading to {0}…"), target);
    }

    public void ShowUploaded(string target, string? link, bool copied, string? note)
    {
        _uploadClick = ChooseAndUploadAsync;
        _uploadButton.IsEnabled = true;
        _status.Text = (link is null
            ? string.Format(L.T("Uploaded to {0}."), target)
            : copied ? string.Format(L.T("Uploaded to {0}. Link copied."), target) : string.Format(L.T("Uploaded to {0}."), target))
            + (note is null ? "" : " " + note);
        if (link is not null && AppController.IsWebLink(link))
        {
            _link = link;
            _linkButton.IsVisible = true;
        }

        // Another destination may still be wanted, so Upload stays when there is more than one.
        _uploadButton.IsVisible = _controller.UploadChoices().Count > 1;
        _dismissal.Refresh();
    }

    public void ShowUploadFailed(string message, Action? retry)
    {
        _status.Text = message;
        _uploadButton.IsEnabled = true;
        _uploadButton.IsVisible = true;
        if (retry is not null)
        {
            SetUploadTitle(L.T("Retry upload"));
            _uploadClick = () =>
            {
                _uploadClick = ChooseAndUploadAsync;
                SetUploadTitle(_uploadTitle);
                retry();
                return Task.CompletedTask;
            };
        }

        _dismissal.Refresh();
    }

    public void ShowUploading(string target)
    {
        _uploadButton.IsEnabled = false;
        _status.Text = $"Uploading to {target}…";
    }

    public void ShowUploaded(string url, bool copied)
    {
        _link = url;
        var host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "link";
        _status.Text = copied ? $"Uploaded. Link copied · {host}" : $"Uploaded to {host}.";
        _uploadButton.IsVisible = false;
        _linkButton.IsVisible = true;
        _dismissal.Refresh();
    }

    public void ShowUploadFailed(string message)
    {
        _status.Text = message;
        _uploadButton.IsEnabled = true;
        _dismissal.Refresh();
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
            return output.Warning ?? "Captured";
        var text = string.Join(", ", parts);
        return char.ToUpperInvariant(text[0]) + text[1..] + "." + (output.Warning is null ? "" : " " + output.Warning);
    }

    // ── Building blocks ────────────────────────────────────────────────────────────

    private static bool IsDark() => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    private static IBrush SymbolBrush() => new SolidColorBrush(IsDark() ? Color.FromRgb(236, 236, 238) : Color.FromRgb(32, 32, 34));

    /// <summary>A system symbol, drawn by macOS at start (see AppController.PrepareSymbolsAsync) and tinted for light or dark.</summary>
    private Control Symbol(string id, double size)
    {
        if (_controller.SymbolPath(id) is { } path)
        {
            try
            {
                return new Border
                {
                    Width = size,
                    Height = size,
                    Background = SymbolBrush(),
                    OpacityMask = new ImageBrush(new Bitmap(path)) { Stretch = Stretch.Uniform },
                };
            }
            catch (Exception ex) when (ex is IOException or ArgumentException)
            {
                MacLog.Warn("card", $"Symbol {id} could not be read: {ex.Message}");
            }
        }

        // Without the symbol files (no helper), a short text label stands in.
        return new TextBlock { Text = id[..1].ToUpperInvariant(), FontSize = size * 0.7, HorizontalAlignment = HorizontalAlignment.Center };
    }

    private Control Tile(CardAction action, bool wide = false)
    {
        var content = wide
            ? (Control)new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, Children = { Symbol(action.Id, 15), new TextBlock { Text = action.Title, FontSize = 11, VerticalAlignment = VerticalAlignment.Center } } }
            : new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center, Children = { Symbol(action.Id, 17), new TextBlock { Text = action.ShortTitle, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center } } };
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(2, wide ? 6 : 7),
            Margin = new Thickness(2),
            CornerRadius = new CornerRadius(9),
        };
        ToolTip.SetTip(button, action.Title);
        // VoiceOver reads this, rather than the type of the tile's content.
        Avalonia.Automation.AutomationProperties.SetName(button, action.Title);
        button.Click += (_, _) => action.Run();
        return button;
    }

    private Control IconButton(CardAction action)
    {
        var button = new Button
        {
            Content = Symbol(action.Id, 15),
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(15),
        };
        ToolTip.SetTip(button, action.Title);
        Avalonia.Automation.AutomationProperties.SetName(button, action.Title);
        button.Click += (_, _) => action.Run();
        return button;
    }

    private static Control Divider() => new Border
    {
        Width = 1,
        Height = 18,
        Margin = new Thickness(4, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128)),
    };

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
        _output = _output with { Copied = ok };
    }

    private void Edit()
    {
        _controller.OpenEditor(_output);
        Close();
    }

    private async Task SaveAsAsync()
    {
        using var interaction = _dismissal.Hold();
        try
        {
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
                return;
            }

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
    }
}
