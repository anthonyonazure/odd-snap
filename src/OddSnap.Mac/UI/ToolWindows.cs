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
/// A short corner notice (a copied colour, a measurement, a saved recording) that never takes
/// focus and leaves on its own. Only one shows at a time.
/// </summary>
internal sealed class ToastWindow : Window
{
    private static ToastWindow? _current;
    private readonly DispatcherTimer _timer;

    private ToastWindow(string title, string message, string? swatchHex, string? actionLabel, Action? action, string? secondLabel, Action? second)
    {
        Title = "OddSnap";
        Width = 320;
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
            text.Children.Add(Ui.Caption(message));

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
                BorderThickness = new Thickness(1)
            };
            DockPanel.SetDock(swatch, Dock.Left);
            row.Children.Add(swatch);
        }

        var close = new Button { Content = "✕", Padding = new Thickness(6, 2), Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Top };
        Avalonia.Automation.AutomationProperties.SetName(close, L.T("Close"));
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        row.Children.Add(close);
        row.Children.Add(text);

        var content = new StackPanel { Spacing = 8, Children = { row } };
        if (actionLabel is not null || secondLabel is not null)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
            if (secondLabel is not null && second is not null)
                buttons.Children.Add(Ui.Button(secondLabel, () => { second(); Close(); }));
            if (actionLabel is not null && action is not null)
                buttons.Children.Add(Ui.Button(actionLabel, () => { action(); Close(); }, primary: true));
            content.Children.Add(buttons);
        }

        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)),
            Child = content,
        };
        border.Bind(Border.BackgroundProperty, border.GetResourceObservable("SystemRegionBrush"));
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
        border.Measure(new Size(320, double.PositiveInfinity));
        Height = Math.Ceiling(border.DesiredSize.Height);
    }

    public static void Show(string title, string message, string? swatchHex = null, string? actionLabel = null, Action? action = null,
        string? secondLabel = null, Action? second = null)
    {
        _current?.Close();
        var toast = new ToastWindow(title, message, swatchHex, actionLabel, action, secondLabel, second);
        var screen = toast.Screens.Primary ?? toast.Screens.All.FirstOrDefault();
        if (screen is not null)
            toast.Position = CaptureCardWindow.CornerPosition(screen.WorkingArea, screen.Scaling, 320, toast.Height);
        _current = toast;
        toast.Show();
        toast._timer.Start();
    }
}

/// <summary>Recognised text, editable, with Copy and on-device translation.</summary>
internal sealed class OcrResultWindow : Window
{
    private static readonly string[] TargetLanguages =
        ["en", "ar", "da", "de", "es", "fi", "fr", "he", "hi", "id", "it", "ja", "ko", "ms", "nb", "nl", "pl", "pt", "ru", "sv", "th", "tr", "uk", "vi", "zh"];

    public OcrResultWindow(AppController controller, string text)
    {
        Title = L.T("Recognized text");
        Icon = Ui.AppIcon();
        Width = 560;
        Height = 420;
        MinWidth = 420;
        MinHeight = 280;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var box = new TextBox { Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        var status = Ui.Caption(controller.Settings.CopyRecognizedText ? L.T("Copied to clipboard") : "");
        var target = new MacComboBox
        {
            ItemsSource = TargetLanguages.Select(L.NativeName).ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(TargetLanguages, controller.Settings.TranslateTo.Split('-')[0])),
            MinWidth = 150,
        };
        ToolTip.SetTip(target, L.T("Translate to"));
        var original = text;

        var translate = Ui.Button(L.T("Translate"), () => { });
        translate.Click += async (_, _) =>
        {
            var to = TargetLanguages[Math.Max(0, target.SelectedIndex)];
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
        };
        var restore = Ui.Button(L.T("Original"), () => box.Text = original);
        var copy = Ui.Button(L.T("Copy"), () =>
        {
            status.Text = new MacPasteboard().WriteText(box.Text ?? "") ? L.T("Copied to clipboard") : L.T("The clipboard refused the text.");
        }, primary: true);

        var bar = new DockPanel { Margin = new Thickness(12, 8), LastChildFill = true };
        var right = Ui.Row(target, translate, restore, copy);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        status.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(status);

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        box.Margin = new Thickness(12, 12, 12, 0);
        root.Children.Add(box);
        Content = root;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.W && e.KeyModifiers.HasFlag(KeyModifiers.Meta))
                Close();
        };
    }
}

/// <summary>The small bar at the top of the screen while recording: time so far and Stop.</summary>
internal sealed class RecordingBarWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly TextBlock _time;
    private readonly Button _stop;
    private readonly DateTime _started = DateTime.Now;

    public RecordingBarWindow(Action stop)
    {
        Title = "OddSnap recording";
        Width = 220;
        Height = 44;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SystemDecorations = SystemDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = Brushes.Red, VerticalAlignment = VerticalAlignment.Center };
        _time = new TextBlock { Text = "0:00", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
        _stop = Ui.Button(L.T("Stop"), stop, primary: true);
        _stop.MinWidth = 70;
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_stop, Dock.Right);
        DockPanel.SetDock(dot, Dock.Left);
        row.Children.Add(_stop);
        row.Children.Add(dot);
        row.Children.Add(_time);
        var border = new Border
        {
            CornerRadius = new CornerRadius(22),
            Padding = new Thickness(14, 6, 6, 6),
            Child = row,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)),
        };
        border.Bind(Border.BackgroundProperty, border.GetResourceObservable("SystemRegionBrush"));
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
            Position = new PixelPoint(area.X + (area.Width - (int)(Width * screen.Scaling)) / 2, area.Y + (int)(10 * screen.Scaling));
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
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var notes = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(release.Notes) ? L.T("No release notes.") : release.Notes,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 200,
        };
        var buttons = Ui.Row(
            Ui.Button(L.T("Skip This Version"), () => { skip(); Close(); }),
            Ui.Button(L.T("Later"), Close),
            Ui.Button(L.T("Install and Reopen"), () => { install(); Close(); }, primary: true));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 10,
            Children =
            {
                Ui.Title(string.Format(L.T("OddSnap {0} is available"), release.Version)),
                Ui.Caption(string.Format(L.T("You have {0}. The update comes from the Mac releases of anthonyonazure/odd-snap."), current)),
                notes,
                buttons,
            },
        };
    }
}
