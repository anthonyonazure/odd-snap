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
}
