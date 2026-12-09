using System.Windows.Threading;
using Microsoft.Win32;
using OddSnap.Capture;
using OddSnap.Helpers;
using OddSnap.Models;
using OddSnap.Native;
using OddSnap.Services;
using OddSnap.UI;

namespace OddSnap;

public partial class App
{
    private FloatingToolbarWindow? _captureToolbarWindow;
    private FloatingToolbarCustomizeWindow? _captureToolbarCustomizeWindow;
    private bool _captureToolbarHiddenForCapture;
    private bool _captureToolbarDisplayHooked;

    private bool IsCaptureToolbarOpen => _captureToolbarWindow is not null;

    /// <summary>Reopens the toolbar at startup when it was open last time.</summary>
    private void InitializeCaptureToolbar()
    {
        if (!_captureToolbarDisplayHooked)
        {
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChangedForToolbar;
            _captureToolbarDisplayHooked = true;
        }

        if (_settingsService?.Settings.FloatingToolbar.Visible == true)
            OpenCaptureToolbar();
    }

    private void ToggleCaptureToolbar() => SetCaptureToolbarOpen(!IsCaptureToolbarOpen);

    private void SetCaptureToolbarOpen(bool open)
    {
        if (open)
            OpenCaptureToolbar();
        else
            CloseCaptureToolbar();
    }

    private void OpenCaptureToolbar()
    {
        if (_settingsService is null || Volatile.Read(ref _isShuttingDown) != 0)
            return;

        var settings = _settingsService.Settings;
        settings.FloatingToolbar.Visible = true;
        if (_captureToolbarWindow is { } existing)
        {
            existing.Relayout();
            existing.BringToFront();
            SaveCaptureToolbarState();
            return;
        }

        var window = new FloatingToolbarWindow(settings);
        window.ActionRequested += OnCaptureToolbarAction;
        window.ToolbarStateChanged += SaveCaptureToolbarState;
        window.CustomizeRequested += ShowCaptureToolbarCustomizer;
        window.SettingsRequested += () => ShowSettings();
        window.CloseRequested += CloseCaptureToolbar;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_captureToolbarWindow, window))
                _captureToolbarWindow = null;
        };
        _captureToolbarWindow = window;
        window.SetRecording(RecordingForm.Current is not null);
        try
        {
            window.ShowToolbar();
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogError("capture-toolbar.show", ex);
            _captureToolbarWindow = null;
            try { window.Close(); } catch (Exception closeEx) { AppDiagnostics.LogError("capture-toolbar.show-cleanup", closeEx); }
            ToastWindow.ShowError("Capture toolbar", "OddSnap could not open the capture toolbar.");
        }

        SaveCaptureToolbarState();
    }

    /// <summary>Closes the toolbar because the person asked to; it stays closed at the next start.</summary>
    private void CloseCaptureToolbar()
    {
        if (_settingsService is null)
            return;

        _settingsService.Settings.FloatingToolbar.Visible = false;
        _captureToolbarHiddenForCapture = false;
        var window = _captureToolbarWindow;
        _captureToolbarWindow = null;
        if (window is not null)
        {
            window.SavePosition();
            window.Close();
        }

        SaveCaptureToolbarState();
    }

    private void SaveCaptureToolbarState()
    {
        _settingsService?.Save();
        _settingsWindow?.RefreshCaptureToolbarSettings();
    }

    /// <summary>Settings changed from the Settings window: open, close or redraw to match.</summary>
    private void ApplyCaptureToolbarSettings()
    {
        if (_settingsService is null)
            return;

        var toolbar = _settingsService.Settings.FloatingToolbar;
        if (toolbar.Visible != IsCaptureToolbarOpen)
        {
            SetCaptureToolbarOpen(toolbar.Visible);
            return;
        }

        if (_captureToolbarWindow is { } window)
        {
            window.Relayout();
            window.RefreshPlacement();
        }

        _captureToolbarCustomizeWindow?.Reload();
        _settingsService.Save();
    }

    private void ResetCaptureToolbarSizeAndPosition()
    {
        if (_settingsService is null)
            return;

        if (_captureToolbarWindow is { } window)
        {
            window.ResetSizeAndPosition();
            return;
        }

        _settingsService.Settings.FloatingToolbar.ResetSizeAndPosition();
        SaveCaptureToolbarState();
    }

    private void ShowCaptureToolbarCustomizer()
    {
        if (_settingsService is null)
            return;

        if (_captureToolbarCustomizeWindow is { } open)
        {
            open.Activate();
            return;
        }

        var window = new FloatingToolbarCustomizeWindow(_settingsService.Settings);
        window.ButtonsChanged += () =>
        {
            _captureToolbarWindow?.Relayout();
            _captureToolbarWindow?.RefreshPlacement();
            SaveCaptureToolbarState();
        };
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_captureToolbarCustomizeWindow, window))
                _captureToolbarCustomizeWindow = null;
            _captureToolbarWindow?.BringToFront();
        };
        _captureToolbarCustomizeWindow = window;
        window.Show();
        window.Activate();
    }

    private void OnCaptureToolbarAction(FloatingToolbarAction action)
    {
        if (_settingsService is null)
            return;

        var settings = _settingsService.Settings;
        if (action.Kind == FloatingToolbarActionKind.Delay)
        {
            // A toggle, not a capture: the toolbar stays open whether pinned or not.
            settings.CaptureDelaySeconds = FloatingToolbarActions.NextDelay(settings.CaptureDelaySeconds);
            _settingsService.Save();
            _captureToolbarWindow?.Relayout();
            _settingsWindow?.RefreshCaptureDelay();
            return;
        }

        // Unpinned, the toolbar works like a launcher: it closes once you pick something.
        if (!settings.FloatingToolbar.Pinned)
            CloseCaptureToolbar();

        switch (action.Kind)
        {
            case FloatingToolbarActionKind.Overlay when action.Mode is { } mode:
                OnToolHotkeyPressed(mode);
                break;
            case FloatingToolbarActionKind.Fullscreen:
                OnFullscreenHotkeyPressed();
                break;
            case FloatingToolbarActionKind.ActiveWindow:
                OnActiveWindowHotkeyPressed();
                break;
            case FloatingToolbarActionKind.ScrollCapture:
                OnScrollCaptureHotkeyPressed();
                break;
            case FloatingToolbarActionKind.LastRegion:
                OnLastRegionHotkeyPressed();
                break;
            case FloatingToolbarActionKind.Record:
                StartOrStopRecording(null);
                break;
            case FloatingToolbarActionKind.RecordGif:
                StartOrStopRecording(RecordingFormat.GIF);
                break;
            case FloatingToolbarActionKind.AiRedirect:
                OnAiRedirectHotkeyPressed();
                break;
            case FloatingToolbarActionKind.History:
                ShowHistory();
                break;
            case FloatingToolbarActionKind.RecentCaptures:
                ShowRecentCaptures();
                break;
            case FloatingToolbarActionKind.Settings:
                ShowSettings();
                break;
        }
    }

    /// <summary>
    /// Called as every capture starts. Windows keeps the toolbar out of captures on Windows 10 2004
    /// and later; on older systems it is hidden until the capture (or recording) ends.
    /// </summary>
    private void PrepareCaptureToolbarForCapture()
    {
        if (_captureToolbarWindow is not { IsVisible: true } window)
            return;

        var bounds = window.GetScreenBounds();
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        uint affinity = 0;
        try { User32.GetWindowDisplayAffinity(handle, out affinity); }
        catch (Exception ex) { AppDiagnostics.LogWarning("capture-toolbar.affinity", "Could not read the toolbar's display affinity.", ex); }
        AppDiagnostics.LogInfo(
            "capture-toolbar.capture",
            $"Capture started with the toolbar open at {bounds.X},{bounds.Y} {bounds.Width}x{bounds.Height}; affinity 0x{affinity:X2}; excluded by Windows {window.IsExcludedFromCapture}; photo mode {FloatingToolbarWindow.CaptureSelfForPhotos}.");

        if (window.IsExcludedFromCapture || FloatingToolbarWindow.CaptureSelfForPhotos)
            return;

        _captureToolbarHiddenForCapture = true;
        window.Hide();
    }

    private void RestoreCaptureToolbarAfterCapture()
    {
        _ = TryPostToAppDispatcher(() =>
        {
            if (!_captureToolbarHiddenForCapture)
                return;

            _captureToolbarHiddenForCapture = false;
            if (_captureToolbarWindow is { } window && Volatile.Read(ref _isShuttingDown) == 0)
                window.Show();
        }, DispatcherPriority.Background, "capture-toolbar.restore-post");
    }

    private void UpdateRecordingUi(bool isRecording)
    {
        _trayIcon?.UpdateRecordingState(isRecording);
        _captureToolbarWindow?.SetRecording(isRecording);
    }

    private void OnDisplaySettingsChangedForToolbar(object? sender, EventArgs e)
    {
        _ = TryPostToAppDispatcher(() =>
        {
            if (_captureToolbarWindow is { } window)
            {
                window.RefreshPlacement();
                _settingsService?.Save();
            }
        }, DispatcherPriority.Background, "capture-toolbar.display-changed-post");
    }

    private void UnhookCaptureToolbarDisplayEvents()
    {
        if (!_captureToolbarDisplayHooked)
            return;

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChangedForToolbar;
        _captureToolbarDisplayHooked = false;
    }

    private void OnTrayToolRequested(string id)
    {
        switch (id)
        {
            case "_fullscreen": OnFullscreenHotkeyPressed(); break;
            case "_activeWindow": OnActiveWindowHotkeyPressed(); break;
            case "_scrollCapture": OnScrollCaptureHotkeyPressed(); break;
            case "_record":
                if (RecordingForm.Current is { } recording) recording.RequestStop();
                else OnGifHotkeyPressed();
                break;
            default:
                var tool = ToolDef.AllTools.FirstOrDefault(tool => tool.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (tool is { Group: 0, Mode: { } mode }) OnToolHotkeyPressed(mode);
                break;
        }
    }
}
