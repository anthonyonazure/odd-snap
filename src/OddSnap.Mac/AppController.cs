using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using OddSnap.Mac.Capture;
using OddSnap.Mac.Hotkeys;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using OddSnap.Mac.UI;

namespace OddSnap.Mac;

/// <summary>
/// The Mac app's coordinator, the counterpart of the Windows App partial class: it owns settings,
/// history, the menu bar icon and the global shortcuts, and runs each capture through the
/// pipeline to the after-capture card.
/// </summary>
internal sealed class AppController : IDisposable
{
    private readonly Application _app;
    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly MacPaths _paths;
    private readonly MacSettingsStore _store;
    private readonly MacHistory _history;
    private readonly CapturePipeline _pipeline;
    private readonly ICaptureEngine _engine;
    private readonly IScreenRecordingPermission _permission = new ScreenRecordingPermission();
    private readonly HotkeyGate _gate = new();
    private readonly Dictionary<string, bool> _hotkeyRegistered = [];
    private MacSettings _settings;
    private IGlobalHotkeys? _hotkeys;
    private TrayIcon? _tray;
    private bool _busy;
    private CaptureCardWindow? _card;
    private SettingsWindow? _settingsWindow;
    private HistoryWindow? _historyWindow;
    private AboutWindow? _aboutWindow;
    private PermissionWindow? _permissionWindow;

    public AppController(Application app, IClassicDesktopStyleApplicationLifetime desktop, MacPaths paths)
    {
        _app = app;
        _desktop = desktop;
        _paths = paths;
        _store = new MacSettingsStore(paths);
        _settings = _store.Load();
        _history = new MacHistory(paths);
        _engine = new ScreencaptureEngine(new DisplayLocator());
        _pipeline = new CapturePipeline(paths, () => _settings, new MacPasteboard(), _history);
    }

    public MacSettings Settings => _settings;
    public MacPaths Paths => _paths;
    public MacHistory History => _history;
    public IScreenRecordingPermission Permission => _permission;

    /// <summary>Whether each action's shortcut is live (false when macOS refused it).</summary>
    public IReadOnlyDictionary<string, bool> HotkeyRegistered => _hotkeyRegistered;

    public void Start(LaunchCommand command, SingleInstance? instance)
    {
        try
        {
            _history.Load();
        }
        catch (Exception ex)
        {
            MacLog.Error("history", ex, "History could not be loaded; continuing without it.");
        }

        try
        {
            _hotkeys = new CarbonHotkeys();
            _hotkeys.Triggered += OnHotkey;
        }
        catch (Exception ex)
        {
            MacLog.Error("hotkeys", ex, "Global shortcuts are unavailable.");
        }

        RegisterHotkeys();
        CreateTrayIcon();

        try
        {
            instance?.Listen(args => Dispatcher.UIThread.Post(() => Run(LaunchCommand.Parse(args))));
        }
        catch (Exception ex)
        {
            MacLog.Error("single-instance", ex, "Could not listen for a second launch.");
        }

        Run(command);
    }

    public void Run(LaunchCommand command)
    {
        switch (command.Action)
        {
            case LaunchAction.Capture:
                _ = CaptureAsync(command.CaptureKind);
                break;
            case LaunchAction.Settings:
                ShowSettings();
                break;
            case LaunchAction.History:
                ShowHistory();
                break;
            case LaunchAction.About:
                ShowAbout();
                break;
            case LaunchAction.Edit when command.Path is not null:
                OpenFileInEditor(command.Path);
                break;
            case LaunchAction.Card when command.Path is not null:
                ShowCardForFile(command.Path);
                break;
            case LaunchAction.Quit:
                Quit();
                break;
        }
    }

    // ── Settings ────────────────────────────────────────────────────────────────

    public void ApplySettings(MacSettings updated)
    {
        updated.Normalize(_paths);
        _settings = updated;
        try
        {
            _store.Save(_settings);
        }
        catch (Exception ex)
        {
            MacLog.Error("settings", ex, "Settings could not be saved.");
        }

        RegisterHotkeys();
        RefreshTrayMenu();
    }

    // ── Shortcuts ───────────────────────────────────────────────────────────────

    /// <summary>Turns global shortcuts off while the settings window records a new one.</summary>
    public void SuspendHotkeys()
    {
        _hotkeys?.UnregisterAll();
        _gate.Clear();
    }

    public void RegisterHotkeys()
    {
        _hotkeyRegistered.Clear();
        if (_hotkeys is null)
            return;
        _hotkeys.UnregisterAll();
        _gate.Clear();
        foreach (var action in HotkeyCatalog.All)
        {
            var combo = _settings.GetHotkey(action);
            if (combo is null)
                continue;
            _hotkeyRegistered[action.Id] = _hotkeys.Register(action.Id, combo);
        }
    }

    private void OnHotkey(string actionId, bool pressed)
    {
        if (pressed)
        {
            _gate.Press(actionId, _busy);
            return;
        }

        if (!_gate.Release(actionId))
            return;

        Dispatcher.UIThread.Post(() => RunAction(actionId));
    }

    private void RunAction(string actionId)
    {
        if (actionId == HotkeyCatalog.CaptureArea.Id)
            _ = CaptureAsync(CaptureKind.Area);
        else if (actionId == HotkeyCatalog.CaptureWindow.Id)
            _ = CaptureAsync(CaptureKind.Window);
        else if (actionId == HotkeyCatalog.CaptureFullScreen.Id)
            _ = CaptureAsync(CaptureKind.FullScreen);
    }

    // ── Capture ─────────────────────────────────────────────────────────────────

    public async Task CaptureAsync(CaptureKind kind)
    {
        if (_busy)
            return;
        _busy = true;
        try
        {
            if (!EnsureScreenRecording())
                return;

            _card?.Close();
            var frontmost = MacShell.FrontmostAppName();
            var temporary = _paths.NewTemporaryCapturePath();
            var request = new CaptureRequest(kind, temporary, PlaySound: !_settings.MuteSounds, _settings.IncludeWindowShadow);
            var result = await _engine.CaptureAsync(request);
            switch (result.Outcome)
            {
                case CaptureOutcome.Captured:
                    var capturedAt = DateTime.Now;
                    var output = await Task.Run(() => _pipeline.Process(result.FilePath!, capturedAt, frontmost));
                    ShowCard(output);
                    break;
                case CaptureOutcome.Cancelled:
                    MacLog.Info("capture", $"{kind} capture cancelled.");
                    break;
                case CaptureOutcome.Failed:
                    MacLog.Warn("capture", $"{kind} capture failed: {result.Error}");
                    NoticeWindow.Show("The screenshot didn't work", result.Error ?? "macOS did not return an image.");
                    break;
            }
        }
        catch (Exception ex)
        {
            MacLog.Error("capture", ex, "Capture failed.");
            NoticeWindow.Show("The screenshot didn't work", ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>
    /// Checks the Screen Recording grant on first use. When it is missing, macOS shows its own
    /// prompt the first time, and OddSnap explains the switch and the reopen macOS requires.
    /// </summary>
    private bool EnsureScreenRecording()
    {
        if (_permission.IsGranted())
            return true;

        _permission.Request();
        if (_permission.IsGranted())
            return true;

        ShowPermissionWindow();
        return false;
    }

    public void ShowPermissionWindow()
    {
        if (_permissionWindow is { IsVisible: true })
        {
            _permissionWindow.Activate();
            return;
        }

        _permissionWindow = new PermissionWindow(_permission, Relaunch);
        _permissionWindow.Closed += (_, _) => _permissionWindow = null;
        MacShell.ActivateApp();
        _permissionWindow.Show();
    }

    // ── Windows ─────────────────────────────────────────────────────────────────

    private void ShowCard(CaptureOutput output)
    {
        _card?.Close();
        _card = new CaptureCardWindow(this, output, _settings.AfterCapture);
        _card.Closed += (_, _) => _card = null;
        _card.ShowNear();
    }

    private void ShowCardForFile(string path)
    {
        var output = LoadExisting(path);
        if (output is not null)
            ShowCard(output);
    }

    public void OpenEditor(CaptureOutput output)
    {
        _card?.Close();
        var editor = new EditorWindow(this, output);
        MacShell.ActivateApp();
        editor.Show();
        editor.Activate();
    }

    public void OpenFileInEditor(string path)
    {
        var output = LoadExisting(path);
        if (output is not null)
            OpenEditor(output);
    }

    public CaptureOutput SaveEdited(CaptureOutput original, byte[] png, bool copy) => _pipeline.ReplaceWithEdited(original, png, copy);

    public bool CopyToClipboard(byte[] png) => new MacPasteboard().WritePng(png);

    private CaptureOutput? LoadExisting(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var png = Path.GetExtension(full).Equals(".png", StringComparison.OrdinalIgnoreCase)
                ? File.ReadAllBytes(full)
                : ImageFiles.ToPng(File.ReadAllBytes(full));
            if (!ImageFiles.TryReadPngSize(png, out var width, out var height))
                throw new InvalidDataException("Not a readable image.");
            var entry = _history.Entries.FirstOrDefault(e => string.Equals(e.FilePath, full, StringComparison.Ordinal));
            return new CaptureOutput(full, png, width, height, File.GetLastWriteTime(full), true, false, entry);
        }
        catch (Exception ex)
        {
            MacLog.Error("open", ex, $"Could not open {path}.");
            NoticeWindow.Show("OddSnap couldn't open that image", ex.Message);
            return null;
        }
    }

    public void ShowSettings()
    {
        if (_settingsWindow is { IsVisible: true })
        {
            MacShell.ActivateApp();
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(this);
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            RegisterHotkeys();
        };
        MacShell.ActivateApp();
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    public void ShowHistory()
    {
        if (_historyWindow is { IsVisible: true })
        {
            MacShell.ActivateApp();
            _historyWindow.Activate();
            return;
        }

        _historyWindow = new HistoryWindow(this);
        _historyWindow.Closed += (_, _) => _historyWindow = null;
        MacShell.ActivateApp();
        _historyWindow.Show();
        _historyWindow.Activate();
    }

    public void ShowAbout()
    {
        if (_aboutWindow is { IsVisible: true })
        {
            MacShell.ActivateApp();
            _aboutWindow.Activate();
            return;
        }

        _aboutWindow = new AboutWindow();
        _aboutWindow.Closed += (_, _) => _aboutWindow = null;
        MacShell.ActivateApp();
        _aboutWindow.Show();
        _aboutWindow.Activate();
    }

    public void OpenCapturesFolder()
    {
        var folder = _settings.SaveToFile ? _settings.SaveDirectory : _paths.HistoryDirectory;
        Directory.CreateDirectory(folder);
        MacShell.Open(folder);
    }

    // ── Menu bar ────────────────────────────────────────────────────────────────

    private void CreateTrayIcon()
    {
        using var stream = AssetLoader.Open(new Uri("avares://OddSnap/Assets/menubar-template.png"));
        _tray = new TrayIcon
        {
            Icon = new WindowIcon(stream),
            ToolTipText = "OddSnap",
            Menu = BuildMenu(),
            IsVisible = true,
        };
        MacOSProperties.SetIsTemplateIcon(_tray, true);
        TrayIcon.SetIcons(_app, [_tray]);
    }

    private void RefreshTrayMenu()
    {
        if (_tray is not null)
            _tray.Menu = BuildMenu();
    }

    private NativeMenu BuildMenu()
    {
        var menu = new NativeMenu();
        menu.Add(CaptureItem(HotkeyCatalog.CaptureArea, CaptureKind.Area));
        menu.Add(CaptureItem(HotkeyCatalog.CaptureWindow, CaptureKind.Window));
        menu.Add(CaptureItem(HotkeyCatalog.CaptureFullScreen, CaptureKind.FullScreen));
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(Item("History…", ShowHistory));
        menu.Add(Item("Open Captures Folder", OpenCapturesFolder));
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(Item("Settings…", ShowSettings, new KeyGesture(Key.OemComma, KeyModifiers.Meta)));
        menu.Add(Item("About OddSnap", ShowAbout));
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(Item("Quit OddSnap", Quit, new KeyGesture(Key.Q, KeyModifiers.Meta)));
        return menu;
    }

    private NativeMenuItem CaptureItem(HotkeyAction action, CaptureKind kind)
    {
        var combo = _settings.GetHotkey(action);
        return Item(action.Title, () => _ = CaptureAsync(kind), combo is null ? null : ToGesture(combo));
    }

    private static NativeMenuItem Item(string header, Action onClick, KeyGesture? gesture = null)
    {
        var item = new NativeMenuItem(header) { Gesture = gesture };
        item.Click += (_, _) => onClick();
        return item;
    }

    internal static KeyGesture? ToGesture(HotkeyCombo combo)
    {
        var physical = MacKeyCodes.ToPhysicalKey(combo.KeyCode);
        if (physical is null)
            return null;
        var key = physical.Value.ToQwertyKey();
        if (key == Key.None)
            return null;
        var modifiers = KeyModifiers.None;
        if (combo.Modifiers.HasFlag(HotkeyModifiers.Control)) modifiers |= KeyModifiers.Control;
        if (combo.Modifiers.HasFlag(HotkeyModifiers.Option)) modifiers |= KeyModifiers.Alt;
        if (combo.Modifiers.HasFlag(HotkeyModifiers.Shift)) modifiers |= KeyModifiers.Shift;
        if (combo.Modifiers.HasFlag(HotkeyModifiers.Command)) modifiers |= KeyModifiers.Meta;
        return new KeyGesture(key, modifiers);
    }

    // ── Lifetime ────────────────────────────────────────────────────────────────

    public void Quit() => _desktop.Shutdown();

    /// <summary>Starts a fresh copy of OddSnap and quits this one; macOS applies a new Screen Recording grant only after a reopen.</summary>
    public void Relaunch()
    {
        var bundle = AppBundlePath();
        if (bundle is null)
        {
            NoticeWindow.Show("Reopen OddSnap", "Quit OddSnap from the menu bar, then open it again from Applications.");
            return;
        }

        try
        {
            var startInfo = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add("sleep 1; /usr/bin/open \"$0\"");
            startInfo.ArgumentList.Add(bundle);
            Process.Start(startInfo)?.Dispose();
        }
        catch (Exception ex)
        {
            MacLog.Error("relaunch", ex, "Could not start a new copy.");
        }

        Quit();
    }

    /// <summary>The OddSnap.app folder this copy runs from, or null when it runs outside a bundle.</summary>
    internal static string? AppBundlePath()
    {
        var macOsDir = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd('/'));
        var bundle = macOsDir.Parent?.Parent;
        return bundle is not null && bundle.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? bundle.FullName : null;
    }

    public void Dispose()
    {
        _hotkeys?.Dispose();
        _hotkeys = null;
        if (_tray is not null)
        {
            _tray.IsVisible = false;
            _tray.Dispose();
        }
    }
}
