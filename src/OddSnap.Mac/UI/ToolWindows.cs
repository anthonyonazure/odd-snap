using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;

namespace OddSnap.Mac.UI;

/// <summary>
/// A short corner notice (a copied colour, a measurement, a saved GIF) that never takes focus and
/// leaves on its own. Only one shows at a time. It wears the same rounded, shadowed look as the
/// capture card.
/// </summary>
internal sealed class ToastWindow : Window
{
    private const double ToastWidth = 340;
    private const double Shadow = 10;
    private static ToastWindow? _current;
    private readonly DispatcherTimer _timer;

    private ToastWindow(string title, string message, string? swatchHex, string? actionLabel, Action? action, string? secondLabel, Action? second)
    {
        Title = "OddSnap";
        Width = ToastWidth + Shadow * 2;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SystemDecorations = SystemDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(message))
        {
            var detail = Ui.Caption(message);
            detail.FontSize = 12;
            text.Children.Add(detail);
        }

        var row = new DockPanel { LastChildFill = true };
        if (swatchHex is not null && Color.TryParse(swatchHex, out var color))
        {
            var swatch = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(color),
                Margin = new Thickness(0, 0, 10, 0),
                BorderBrush = new SolidColorBrush(Color.FromArgb(80, 128, 128, 128)),
                BorderThickness = new Thickness(1),
            };
            DockPanel.SetDock(swatch, Dock.Left);
            row.Children.Add(swatch);
        }

        var close = new Button
        {
            Content = "✕",
            FontSize = 11,
            Padding = new Thickness(6, 2),
            MinHeight = 0,
            MinWidth = 0,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, -2, -4, 0),
        };
        Avalonia.Automation.AutomationProperties.SetName(close, L.T("Close"));
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        row.Children.Add(close);
        row.Children.Add(text);

        var content = new StackPanel { Spacing = 10, Children = { row } };
        if (actionLabel is not null || secondLabel is not null)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            if (secondLabel is not null && second is not null)
                buttons.Children.Add(Ui.Button(secondLabel, () => { second(); Close(); }));
            if (actionLabel is not null && action is not null)
                buttons.Children.Add(Ui.Button(actionLabel, () => { action(); Close(); }, primary: true));
            content.Children.Add(buttons);
        }

        var border = Ui.Themed(new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12),
            BorderThickness = new Thickness(0.5),
            Margin = new Thickness(Shadow),
            BoxShadow = BoxShadows.Parse("0 4 14 0 #38000000"),
            Child = content,
        }, Border.BackgroundProperty, "OsGroupBrush");
        Ui.Themed(border, Border.BorderBrushProperty, "OsGroupBorderBrush");
        Content = border;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(actionLabel is null ? 4 : 8) };
        _timer.Tick += (_, _) => Close();
        PointerEntered += (_, _) => _timer.Stop();
        PointerExited += (_, _) => _timer.Start();
        Closed += (_, _) =>
        {
            _timer.Stop();
            if (ReferenceEquals(_current, this))
                _current = null;
        };
        border.Measure(new Size(ToastWidth + Shadow * 2, double.PositiveInfinity));
        Height = Math.Ceiling(border.DesiredSize.Height);
    }

    public static void Show(string title, string message, string? swatchHex = null, string? actionLabel = null, Action? action = null,
        string? secondLabel = null, Action? second = null) => ShowWindow(title, message, swatchHex, actionLabel, action, secondLabel, second);

    public static Window ShowWindow(string title, string message, string? swatchHex = null, string? actionLabel = null, Action? action = null,
        string? secondLabel = null, Action? second = null)
    {
        _current?.Close();
        var toast = new ToastWindow(title, message, swatchHex, actionLabel, action, secondLabel, second);
        var screen = toast.Screens.Primary ?? toast.Screens.All.FirstOrDefault();
        if (screen is not null)
        {
            var corner = CaptureCardWindow.CornerPosition(screen.WorkingArea, screen.Scaling, toast.Width, toast.Height);
            // The shadow margin sits inside the window, so pull it into the screen's margin.
            toast.Position = new PixelPoint(corner.X + (int)(Shadow * screen.Scaling), corner.Y + (int)(Shadow * screen.Scaling));
        }

        _current = toast;
        toast.Show();
        toast._timer.Start();
        return toast;
    }
}

/// <summary>Recognised text, editable, with Copy and on-device translation.</summary>
internal sealed class OcrResultWindow : Window
{
    private static readonly string[] TargetLanguages =
        ["en", "ar", "da", "de", "es", "fi", "fr", "he", "hi", "id", "it", "ja", "ko", "ms", "nb", "nl", "pl", "pt", "ru", "sv", "th", "tr", "uk", "vi", "zh"];

    /// <param name="translateNow">Translate as soon as the window opens (the card's Translate Text).</param>
    public OcrResultWindow(AppController controller, string text, bool translateNow = false)
    {
        Title = L.T("Recognized text");
        Icon = Ui.AppIcon();
        Width = 600;
        Height = 440;
        MinWidth = 500;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.CloseOnCommandW(this);

        var box = new TextBox
        {
            Text = text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(14, 12),
        };
        Avalonia.Automation.AutomationProperties.SetName(box, L.T("Recognized text"));
        var page = Ui.Themed(new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(0.5),
            Margin = new Thickness(Ui.WindowPadding, Ui.WindowPadding, Ui.WindowPadding, 0),
            Child = box,
            ClipToBounds = true,
        }, Border.BackgroundProperty, "OsGroupBrush");
        Ui.Themed(page, Border.BorderBrushProperty, "OsGroupBorderBrush");

        var status = Ui.Caption(controller.Settings.CopyRecognizedText ? L.T("Copied to clipboard") : " ");
        status.TextWrapping = TextWrapping.NoWrap;
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        var targetIndex = Math.Max(0, Array.IndexOf(TargetLanguages, controller.Settings.TranslateTo.Split('-')[0]));
        var target = Ui.Popup(TargetLanguages.Select(L.NativeName).ToList(), targetIndex, i => targetIndex = i, 140, "Translate to");
        ToolTip.SetTip(target, L.T("Translate to"));
        var original = text;

        var translate = Ui.Button(L.T("Translate"), () => { });
        async Task TranslateAsync()
        {
            var to = TargetLanguages[targetIndex];
            translate.IsEnabled = false;
            status.Text = L.T("Translating…");
            var (ok, result) = await controller.TranslateAsync(original, controller.Settings.TranslateFrom, to);
            translate.IsEnabled = true;
            if (ok)
            {
                box.Text = result;
                status.Text = string.Format(L.T("Translated to {0} on this Mac."), L.NativeName(to));
                var updated = controller.Settings.Clone();
                updated.TranslateTo = to;
                controller.ApplySettings(updated);
            }
            else
            {
                status.Text = result;
            }
        }

        translate.Click += async (_, _) => await TranslateAsync();
        if (translateNow)
            Opened += async (_, _) => await TranslateAsync();
        var restore = Ui.Button(L.T("Original"), () => box.Text = original);
        var copy = Ui.Button(L.T("Copy"), () =>
        {
            status.Text = new MacPasteboard().WriteText(box.Text ?? "") ? L.T("Copied to clipboard") : L.T("The clipboard refused the text.");
        }, primary: true);

        // Translation on the left, Copy on the right, the status line on its own row above them,
        // so nothing has to squeeze when the window is narrow.
        var translateGroup = Ui.Row(target, translate, restore);
        var bar = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(translateGroup, Dock.Left);
        DockPanel.SetDock(copy, Dock.Right);
        bar.Children.Add(translateGroup);
        bar.Children.Add(copy);
        var footer = new StackPanel { Spacing = 8, Margin = new Thickness(Ui.WindowPadding, 10, Ui.WindowPadding, 16), Children = { status, bar } };

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(page);
        Content = root;
    }
}

/// <summary>The small bar at the top of the screen while recording: what is being recorded, time so far, and Stop.</summary>
internal sealed class RecordingBarWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly TextBlock _time;
    private readonly Button _stop;
    private readonly DateTime _started = DateTime.Now;

    public RecordingBarWindow(Action stop, string kind = "Video")
    {
        Title = "OddSnap recording";
        Width = 260;
        Height = 56;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SystemDecorations = SystemDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30)), VerticalAlignment = VerticalAlignment.Center };
        _time = new TextBlock { Text = "0:00", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) };
        var label = Ui.Caption(L.T(kind));
        label.VerticalAlignment = VerticalAlignment.Center;
        label.TextWrapping = TextWrapping.NoWrap;
        _stop = Ui.Button(L.T("Stop"), stop, primary: true);
        _stop.MinWidth = 64;
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_stop, Dock.Right);
        DockPanel.SetDock(dot, Dock.Left);
        DockPanel.SetDock(_time, Dock.Left);
        row.Children.Add(_stop);
        row.Children.Add(dot);
        row.Children.Add(_time);
        row.Children.Add(label);
        var border = Ui.Themed(new Border
        {
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(16, 6, 6, 6),
            Margin = new Thickness(8),
            Child = row,
            BorderThickness = new Thickness(0.5),
            BoxShadow = BoxShadows.Parse("0 3 10 0 #38000000"),
        }, Border.BackgroundProperty, "OsGroupBrush");
        Ui.Themed(border, Border.BorderBrushProperty, "OsGroupBorderBrush");
        Content = border;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => _time.Text = AppController.FormatDuration((DateTime.Now - _started).TotalSeconds);
        Closed += (_, _) => _timer.Stop();
    }

    public void ShowAtTop()
    {
        var screen = Screens.Primary ?? Screens.All.FirstOrDefault();
        if (screen is not null)
        {
            var area = screen.WorkingArea;
            Position = new PixelPoint(area.X + (area.Width - (int)(Width * screen.Scaling)) / 2, area.Y + (int)(4 * screen.Scaling));
        }

        Show();
        _timer.Start();
    }

    public void ShowStopping()
    {
        _stop.IsEnabled = false;
        _time.Text = L.T("Saving…");
        _timer.Stop();
    }
}

/// <summary>Offers a newer Mac release from Anthony's fork.</summary>
internal sealed class UpdateWindow : Window
{
    public UpdateWindow(MacRelease release, Version current, Action install, Action skip)
    {
        Title = L.T("Update available");
        Icon = Ui.AppIcon();
        Width = 520;
        MinWidth = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.CloseOnCommandW(this);

        var notes = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(release.Notes) ? L.T("No release notes.") : release.Notes,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 180,
            MinHeight = 80,
        };
        Avalonia.Automation.AutomationProperties.SetName(notes, L.T("Release notes"));
        Content = Ui.Alert(string.Format(L.T("OddSnap {0} is available"), release.Version),
            string.Format(L.T("You have {0}. The update comes from the Mac releases of anthonyonazure/odd-snap, signed with OddSnap's release key."), current),
            [
                Ui.Button(L.T("Skip This Version"), () => { skip(); Close(); }),
                Ui.Button(L.T("Later"), Close),
                Ui.Button(L.T("Install and Reopen"), () => { install(); Close(); }, primary: true),
            ],
            notes,
            cancelIndex: 1);
    }
}
