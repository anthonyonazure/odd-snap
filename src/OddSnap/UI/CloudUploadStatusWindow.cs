using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OddSnap.Services;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MenuItem = System.Windows.Controls.MenuItem;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBox = System.Windows.Controls.TextBox;

namespace OddSnap.UI;

/// <summary>
/// A small panel in the corner for one cloud upload: the destination and file, a progress bar
/// while it goes, then the link (Open, Copy) or what went wrong with Retry. It never takes the
/// keyboard focus, stays out of captures, and stacks above any other upload panels.
/// </summary>
public sealed class CloudUploadStatusWindow : Window
{
    private static readonly List<CloudUploadStatusWindow> Open = [];
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _message = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly ProgressBar _bar = new() { Height = 4, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 8, 0, 0), IsIndeterminate = true };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
    private readonly DispatcherTimer _closeTimer = new();
    private readonly string _destination;
    private readonly string _file;

    private CloudUploadStatusWindow(string destination, string path)
    {
        _destination = destination;
        _file = Path.GetFileName(path);
        Title = "OddSnap upload";
        Width = 340;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;

        var close = new Button { Content = "✕", Width = 24, Height = 24, Padding = new Thickness(0), BorderThickness = new Thickness(0), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand };
        System.Windows.Automation.AutomationProperties.SetName(close, "Close");
        close.Click += (_, _) => Close();
        var header = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(_title);

        Content = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 10, 10, 12),
            BorderThickness = new Thickness(1),
            Child = new StackPanel { Children = { header, _message, _bar, _buttons } },
        };
        ApplyTheme();
        Theme.Changed += ApplyTheme;
        _closeTimer.Tick += (_, _) => Close();
        Closed += (_, _) =>
        {
            Theme.Changed -= ApplyTheme;
            _closeTimer.Stop();
            Open.Remove(this);
            Arrange();
        };
        // Kept out of captures, like the capture toolbar; ODDSNAP_CAPTURE_SELF=1 lets it be photographed.
        SourceInitialized += (_, _) =>
        {
            if (FloatingToolbarWindow.CaptureSelfForPhotos)
                OddSnapUiCaptureVisibility.Track(this);
            else
                OddSnapUiCaptureVisibility.TrackAlwaysExcluded(this);
        };
    }

    private void ApplyTheme()
    {
        if (Content is not Border border)
            return;
        border.Background = Theme.Brush(Theme.ToastBg);
        border.BorderBrush = Theme.Brush(Theme.ToastBorder);
        _title.Foreground = Theme.Brush(Theme.TextPrimary);
        _message.Foreground = Theme.Brush(Theme.TextSecondary);
        foreach (var child in ((DockPanel)((StackPanel)border.Child).Children[0]).Children.OfType<Button>())
            child.Foreground = Theme.Brush(Theme.TextSecondary);
    }

    /// <summary>Opens a panel for a new upload, already saying it is under way.</summary>
    public static CloudUploadStatusWindow Begin(string destination, string path)
    {
        var window = new CloudUploadStatusWindow(destination, path);
        window._title.Text = string.Format(LocalizationService.Translate("Uploading to {0}"), destination);
        window._message.Text = window._file;
        Open.Add(window);
        window.Show();
        Arrange();
        return window;
    }

    public void ShowProgress(double fraction)
    {
        _bar.IsIndeterminate = false;
        _bar.Value = fraction;
        _message.Text = $"{_file} · {(int)(fraction * 100)}%";
    }

    public void ShowSuccess(string? link, bool copied, string? note)
    {
        _bar.Visibility = Visibility.Collapsed;
        _title.Text = string.Format(LocalizationService.Translate("Uploaded to {0}"), _destination);
        _message.Text = (link is null ? LocalizationService.Translate("No link was copied (this destination is set to no link).")
            : copied ? LocalizationService.Translate("Link copied.") : LocalizationService.Translate("The link couldn't be copied; use Copy link."))
            + (note is null ? "" : " " + note);
        _buttons.Children.Clear();
        if (link is not null)
        {
            if (Uri.TryCreate(link, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                _buttons.Children.Add(Action("Open link", () => OpenLink(link)));
            _buttons.Children.Add(Action("Copy link", () =>
            {
                try
                {
                    ClipboardService.CopyTextToClipboard(link);
                    _message.Text = LocalizationService.Translate("Link copied.");
                }
                catch (Exception ex)
                {
                    _message.Text = ex.Message;
                }
            }));
        }

        _closeTimer.Interval = TimeSpan.FromSeconds(8);
        _closeTimer.Start();
        Arrange();
    }

    public void ShowFailure(string error, Action? retry)
    {
        _closeTimer.Stop();
        _bar.Visibility = Visibility.Collapsed;
        _title.Text = string.Format(LocalizationService.Translate("Upload to {0} failed"), _destination);
        _message.Text = error + " " + LocalizationService.Translate("The capture is still saved on this PC.");
        _buttons.Children.Clear();
        if (retry is not null)
        {
            _buttons.Children.Add(Action("Retry", () =>
            {
                Close();
                retry();
            }));
        }

        _buttons.Children.Add(Action("Close", Close));
        Arrange();
    }

    private Button Action(string text, Action run)
    {
        var button = new Button
        {
            Content = LocalizationService.Translate(text),
            Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(12, 4, 12, 4),
            MinWidth = 72,
        };
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        button.Click += (_, _) => run();
        return button;
    }

    private static void OpenLink(string link)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo { FileName = link, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogWarning("destinations.open-link", ex.Message);
        }
    }

    /// <summary>
    /// Stacks the open panels in the right-hand corner opposite the capture previews (top when
    /// previews show at the bottom, as they do by default), so a panel never covers the preview
    /// and its buttons.
    /// </summary>
    private static void Arrange()
    {
        var area = SystemParameters.WorkArea;
        var fromTop = ToastWindow.PreviewsAtBottom;
        var edge = fromTop ? area.Top + 16 : area.Bottom - 16;
        foreach (var window in Open.ToList())
        {
            window.UpdateLayout();
            var height = window.ActualHeight > 0 ? window.ActualHeight : 110;
            window.Left = area.Right - window.Width - 16;
            window.Top = fromTop ? edge : edge - height;
            edge = fromTop ? window.Top + height + 8 : window.Top - 8;
        }
    }
}
