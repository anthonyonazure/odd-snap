using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OddSnap.Services.Destinations;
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
/// The cloud button on the capture preview: when at least one cloud destination exists, a button
/// at the top of the preview offers "Upload to …" for each one. It is built here, in code, so the
/// upstream toast layout and its button settings stay untouched.
/// </summary>
public partial class ToastWindow
{
    private Button? _cloudButton;

    private void RefreshCloudButton()
    {
        var visible = _previewBitmap is not null && _spec.ShowOverlayButtons && HasSavedFileOnDisk() && App.CloudConnections.Count > 0;
        if (!visible)
        {
            if (_cloudButton is not null)
                _cloudButton.Visibility = Visibility.Collapsed;
            return;
        }

        if (_cloudButton is null)
        {
            if (OfficeBtn.Parent is not Grid overlay)
                return;
            // A real button (not just a shape), so keyboards and screen readers can use it too.
            var face = new FrameworkElementFactory(typeof(Border));
            face.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            face.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            face.AppendChild(presenter);
            _cloudButton = new Button
            {
                Width = 32,
                Height = 32,
                Template = new ControlTemplate(typeof(Button)) { VisualTree = face },
                Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
                Cursor = Cursors.Hand,
                Focusable = true,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 8, 0, 0),
                Opacity = OfficeBtn.Opacity,
                ToolTip = "Upload to a cloud destination",
                Content = new TextBlock
                {
                    Text = "\uE898",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 15,
                    Foreground = Brushes.White,
                },
            };
            System.Windows.Automation.AutomationProperties.SetName(_cloudButton, "Upload to a cloud destination");
            _cloudButton.Click += (_, _) => OpenCloudMenu();
            overlay.Children.Add(_cloudButton);
        }

        _cloudButton.Visibility = Visibility.Visible;
    }

    /// <summary>Whether capture previews appear along the bottom of the screen (so upload panels go to the top).</summary>
    internal static bool PreviewsAtBottom => _position is Models.ToastPosition.Right or Models.ToastPosition.Left;

    private void AnimateCloudButton(double targetOpacity) =>
        _cloudButton?.BeginAnimation(OpacityProperty, Motion.To(targetOpacity, 150, Motion.SmoothOut));

    private bool IsCloudButtonSource(DependencyObject? source) => _cloudButton is not null && IsChildOf(source, _cloudButton);

    private void OpenCloudMenu()
    {
        var path = _savedFilePath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || _cloudButton is null)
            return;

        var wasPinned = _isPinned;
        var remaining = PauseToastAutoDismiss();
        var chosen = false;
        var menu = new ContextMenu { PlacementTarget = _cloudButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, StaysOpen = false };
        foreach (var connection in App.CloudConnections)
        {
            var item = new MenuItem { Header = string.Format(Services.LocalizationService.Translate("Upload to {0}"), connection.DisplayName) };
            var target = connection;
            item.Click += (_, _) =>
            {
                chosen = true;
                var info = _previewBitmap is null ? null : new DestinationCaptureInfo(_previewBitmap.Width, _previewBitmap.Height);
                _ = App.SendToCloudAsync(target, path, info);
            };
            menu.Items.Add(item);
        }

        menu.Closed += (_, _) =>
        {
            if (!wasPinned && !chosen)
                ResumeToastAutoDismiss(remaining);
        };
        menu.IsOpen = true;
    }
}
