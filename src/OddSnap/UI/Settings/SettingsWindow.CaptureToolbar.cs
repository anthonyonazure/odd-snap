using System.Windows;
using System.Windows.Controls;
using OddSnap.Models;
using OddSnap.Services;

namespace OddSnap.UI;

public partial class SettingsWindow
{
    private FloatingToolbarButtonsEditor? _captureToolbarEditor;
    private bool _suppressCaptureToolbarChange;

    /// <summary>Show, pin, always in front, layout or buttons changed on this page.</summary>
    public event Action? CaptureToolbarSettingsChanged;
    public event Action? CaptureToolbarResetRequested;

    private void LoadCaptureToolbarSettings()
    {
        if (_captureToolbarEditor is null)
        {
            ToolbarAppearance.Changed += RefreshToolbarPreviewFromSystem;
            Closed += (_, _) => ToolbarAppearance.Changed -= RefreshToolbarPreviewFromSystem;
            _captureToolbarEditor = new FloatingToolbarButtonsEditor(_settingsService.Settings) { Margin = new Thickness(12) };
            _captureToolbarEditor.Changed += () => CaptureToolbarSettingsChanged?.Invoke();
            CaptureToolbarButtonsHost.Children.Clear();
            CaptureToolbarButtonsHost.Children.Add(_captureToolbarEditor);
        }

        RefreshCaptureToolbarSettings();
    }

    /// <summary>Re-reads the toolbar settings, for changes made on the toolbar itself.</summary>
    public void RefreshCaptureToolbarSettings()
    {
        var toolbar = _settingsService.Settings.FloatingToolbar;
        _suppressCaptureToolbarChange = true;
        try
        {
            ToolbarColourCombo.SelectedIndex = (int)toolbar.Colour;
            ToolbarTransparencySlider.Value = Math.Round((1 - toolbar.BackgroundOpacity) * 100);
            CaptureUnfocusedCheck.IsChecked = _settingsService.Settings.CaptureUnfocusedWindows;
            RefreshToolbarPreview();
            CaptureToolbarShowCheck.IsChecked = toolbar.Visible;
            CaptureToolbarPinCheck.IsChecked = toolbar.Pinned;
            CaptureToolbarTopmostCheck.IsChecked = toolbar.AlwaysOnTop;
            CaptureToolbarLayoutCombo.SelectedIndex = toolbar.Layout switch
            {
                FloatingToolbarLayout.Vertical => 1,
                FloatingToolbarLayout.Dial => 2,
                FloatingToolbarLayout.Panel => 3,
                _ => 0,
            };
            _captureToolbarEditor?.Reload();
        }
        finally
        {
            _suppressCaptureToolbarChange = false;
        }
    }

    /// <summary>The toolbar's Delay button changed the capture delay.</summary>
    public void RefreshCaptureDelay()
    {
        _suppressCaptureSavePreferenceChange = true;
        try
        {
            CaptureDelayCombo.SelectedIndex = _settingsService.Settings.CaptureDelaySeconds switch { 3 => 1, 5 => 2, 10 => 3, _ => 0 };
        }
        finally
        {
            _suppressCaptureSavePreferenceChange = false;
        }
    }

    private void CaptureToolbarToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _suppressCaptureToolbarChange)
            return;

        var toolbar = _settingsService.Settings.FloatingToolbar;
        if (ReferenceEquals(sender, CaptureToolbarShowCheck))
            toolbar.Visible = CaptureToolbarShowCheck.IsChecked == true;
        else if (ReferenceEquals(sender, CaptureToolbarPinCheck))
            toolbar.Pinned = CaptureToolbarPinCheck.IsChecked == true;
        else if (ReferenceEquals(sender, CaptureToolbarTopmostCheck))
            toolbar.AlwaysOnTop = CaptureToolbarTopmostCheck.IsChecked == true;
        else
            return;

        CaptureToolbarSettingsChanged?.Invoke();
    }

    private void CaptureToolbarLayoutCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _suppressCaptureToolbarChange)
            return;

        if (CaptureToolbarLayoutCombo.SelectedItem is not ComboBoxItem { Tag: string tag } ||
            !Enum.TryParse<FloatingToolbarLayout>(tag, out var layout))
            return;

        _settingsService.Settings.FloatingToolbar.Layout = layout;
        CaptureToolbarSettingsChanged?.Invoke();
    }

    private void CaptureToolbarResetBtn_Click(object sender, RoutedEventArgs e)
        => CaptureToolbarResetRequested?.Invoke();

    private void RefreshToolbarPreviewFromSystem()
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(() => { if (IsLoaded) RefreshToolbarPreview(); });
    }

    private void RefreshToolbarPreview()
    {
        var settings = _settingsService.Settings.FloatingToolbar;
        ToolbarCustomColourButton.IsEnabled = settings.Colour == ToolbarColour.Custom;
        ToolbarTransparencyLabel.Text = $"{Math.Round((1 - settings.BackgroundOpacity) * 100)}% transparent (maximum 65%)";
        ToolbarAppearance.Apply(ToolbarPreviewHost, settings);
        var preview = new Border { Padding = new Thickness(12), CornerRadius = new CornerRadius(8) };
        preview.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        var button = new FloatingToolbarButton { Content = "Capture area", Padding = new Thickness(12, 8, 12, 8) };
        button.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        preview.Child = button;
        ToolbarPreviewHost.Children.Clear();
        ToolbarPreviewHost.Children.Add(preview);
    }

    private void ToolbarAppearance_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _suppressCaptureToolbarChange || ToolbarColourCombo.SelectedIndex < 0) return;
        _settingsService.Settings.FloatingToolbar.Colour = (ToolbarColour)ToolbarColourCombo.SelectedIndex;
        SaveToolbarAppearance();
    }

    private void ToolbarTransparency_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _suppressCaptureToolbarChange) return;
        _settingsService.Settings.FloatingToolbar.BackgroundOpacity = 1 - ToolbarTransparencySlider.Value / 100;
        SaveToolbarAppearance();
    }

    private void ToolbarCustomColour_Click(object sender, RoutedEventArgs e)
    {
        // The existing capture eyedropper samples screen pixels; this picker supports RGB input too.
        using var picker = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.ColorTranslator.FromHtml(_settingsService.Settings.FloatingToolbar.CustomColour)
        };
        if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        _settingsService.Settings.FloatingToolbar.CustomColour = $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
        SaveToolbarAppearance();
    }

    private void SaveToolbarAppearance()
    {
        _settingsService.Save();
        RefreshToolbarPreview();
        CaptureToolbarSettingsChanged?.Invoke();
    }

    private void CaptureUnfocused_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _suppressCaptureToolbarChange) return;
        _settingsService.Settings.CaptureUnfocusedWindows = CaptureUnfocusedCheck.IsChecked == true;
        _settingsService.Save();
    }
}
