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
using OddSnap.Services;

namespace OddSnap.Mac;

/// <summary>
/// The Mac app's coordinator, the counterpart of the Windows App partial class: it owns settings,
/// history, the menu bar icon and the global shortcuts, and runs each capture through the
/// pipeline to the after-capture card.
/// </summary>
internal sealed partial class AppController : IDisposable
{
    private readonly Application _app;
    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly MacPaths _paths;
    private readonly MacSettingsStore _store;
    private readonly MacHistory _history;
    private readonly CapturePipeline _pipeline;
    private readonly ClipboardLinkGuard _clipboardLinks = new(new MacPasteboard());
    private readonly ICaptureEngine _engine;
    private readonly INativeHelper _native = new NativeHelper();
    private readonly IScreenRecordingPermission _permission = new ScreenRecordingPermission();
    private readonly HotkeyPressFilter _pressFilter = new();
    private readonly Dictionary<string, bool> _hotkeyRegistered = [];
    private MacSettings _settings;
    private IGlobalHotkeys? _hotkeys;
    private TrayIcon? _tray;
    private string _lastSecretFailures = "";
    private readonly Dictionary<string, NativeMenuItem> _captureMenuItems = [];
    private readonly Dictionary<int, NativeMenuItem> _delayMenuItems = [];
    private NativeMenuItem? _recordMenuItem;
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
        _store = new MacSettingsStore(paths, new MacKeychain());
        _settings = _store.Load();
        _history = new MacHistory(paths);
        // OddSnap's own overlay when the native helper is in the app; macOS's screencapture otherwise
        // (for example when running straight from a build folder).
        _engine = _native.Available ? new NativeCaptureEngine(_native) : new ScreencaptureEngine(new DisplayLocator());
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
        L.Use(_settings.Language);
        // Only the copy that owns the single-instance socket gets here, so nothing else is using the cache.
        var swept = Cache.Sweep(includeUpdates: true);
        if (swept > 0)
            MacLog.Info("cache", $"Removed {swept} temporary files left from an earlier run.");
        try
        {
            _history.Load();
        }
        catch (Exception ex)
        {
            MacLog.Error("history", ex, "History could not be loaded; continuing without it.");
        }

        LoadDestinations();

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
        StartMenuBar();
        _ = PrepareSymbolsAsync();

        try
        {
            instance?.Listen(args => Dispatcher.UIThread.Post(() => Run(LaunchCommand.Parse(args))));
        }
        catch (Exception ex)
        {
            MacLog.Error("single-instance", ex, "Could not listen for a second launch.");
        }

        Run(command);
        CheckForUpdatesInBackground();
    }

    public void Run(LaunchCommand command)
    {
        switch (command.Action)
        {
            case LaunchAction.Capture:
                _ = CaptureAsync(command.CaptureKind, command.DelaySeconds, command.Script);
                break;
            case LaunchAction.Tool:
                _pendingScript = command.Script;
                RunTool(command.ToolName);
                break;
            case LaunchAction.CheckUpdates:
                _ = CheckForUpdatesAsync(userAsked: true);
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
                if (command.OpenMore)
                    _card?.OpenMore();
                break;
            case LaunchAction.OpenMenu:
                OpenMenuBar();
                break;
            case LaunchAction.Preview when command.Path is not null:
                ShowPreview(command.Path, command.Size, command.CheckLayout);
                break;
            case LaunchAction.Quit:
                Quit();
                break;
            case LaunchAction.UploadTo:
                _ = RunUploadCommandAsync(command.Path, command.ToolName);
                break;
            case LaunchAction.DestinationImport:
                RunImportCommand(command.Path);
                break;
            case LaunchAction.DestinationTest:
                _ = RunTestCommandAsync(command.ToolName);
                break;
            case LaunchAction.DestinationSignIn:
                _ = RunSignInCommandAsync(command.ToolName);
                break;
            case LaunchAction.DestinationDeleteFile when FindConnection(command.ToolName) is { } owner && command.Path is { Length: > 0 } remote:
                _ = Task.Run(async () =>
                {
                    var deleted = await Destinations.DeleteAsync(owner, new OddSnap.Services.Destinations.DestinationStored(remote), CancellationToken.None);
                    MacLog.Info("destinations", deleted.Success ? $"Deleted {remote} from {owner.Id}." : $"Couldn't delete {remote} from {owner.Id}: {deleted.Error}");
                });
                break;
            case LaunchAction.DestinationRemove when FindConnection(command.ToolName) is { } connection:
                RemoveConnection(connection);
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
            var failed = _store.Save(_settings);
            var summary = string.Join(", ", failed);
            if (failed.Count > 0 && summary != _lastSecretFailures)
            {
                MacLog.Warn("settings", $"The Keychain refused {summary}.");
                NoticeWindow.Show(L.T("Couldn't save to the Keychain"),
                    $"macOS refused to update {summary} in the Keychain. The change isn't saved: next time OddSnap opens it will use what the Keychain holds. Try again, or check Keychain Access.");
            }

            _lastSecretFailures = summary;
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
    }

    public void RegisterHotkeys()
    {
        _hotkeyRegistered.Clear();
        if (_hotkeys is null)
            return;
        _hotkeys.UnregisterAll();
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
        if (!pressed)
        {
            MacLog.Info("hotkeys", $"Released {actionId}.");
            return;
        }

        if (!_pressFilter.ShouldRun(actionId, _busy, TimeSpan.FromMilliseconds(Environment.TickCount64)))
        {
            MacLog.Info("hotkeys", $"Pressed {actionId}; ignored because a capture is already running.");
            return;
        }

        MacLog.Info("hotkeys", $"Pressed {actionId}.");
        Dispatcher.UIThread.Post(() => RunAction(actionId));
    }

    private string? _pendingScript;

    /// <summary>The scripted selection a launch asked for, used once.</summary>
    private string? TakeScript()
    {
        var script = _pendingScript;
        _pendingScript = null;
        return script;
    }

    private void RunTool(string? name)
    {
        switch (name)
        {
            case "ocr": _ = RecognizeTextAsync(); break;
            case "scan": _ = ScanCodeAsync(); break;
            case "picker": _ = PickColorAsync(); break;
            case "ruler": _ = RulerAsync(); break;
            case "sticker": _ = StickerFromSelectionAsync(); break;
            case "upscale": _ = UpscaleFromSelectionAsync(); break;
            case "scroll": _ = ScrollingCaptureAsync(); break;
            case "record": _ = ToggleRecordingAsync(); break;
            case "stop-recording": StopRecording(); break;
        }
    }

    private void RunAction(string actionId)
    {
        if (actionId == HotkeyCatalog.CaptureMenu.Id)
            OpenCaptureMenu();
        else if (actionId == HotkeyCatalog.CaptureArea.Id)
            _ = CaptureAsync(CaptureKind.Area);
        else if (actionId == HotkeyCatalog.CaptureWindow.Id)
            _ = CaptureAsync(CaptureKind.Window);
        else if (actionId == HotkeyCatalog.CaptureFullScreen.Id)
            _ = CaptureAsync(CaptureKind.FullScreen);
        else if (actionId == HotkeyCatalog.ScrollingCapture.Id)
            _ = ScrollingCaptureAsync();
        else if (actionId == HotkeyCatalog.RecordScreen.Id)
            _ = ToggleRecordingAsync();
        else if (actionId == HotkeyCatalog.RecognizeText.Id)
            _ = RecognizeTextAsync();
        else if (actionId == HotkeyCatalog.ScanCode.Id)
            _ = ScanCodeAsync();
        else if (actionId == HotkeyCatalog.PickColor.Id)
            _ = PickColorAsync();
        else if (actionId == HotkeyCatalog.Ruler.Id)
            _ = RulerAsync();
        else if (actionId == HotkeyCatalog.Sticker.Id)
            _ = StickerFromSelectionAsync();
        else if (actionId == HotkeyCatalog.Upscale.Id)
            _ = UpscaleFromSelectionAsync();
    }

    // ── Capture ─────────────────────────────────────────────────────────────────

    public Task CaptureAsync(CaptureKind kind, int? delaySeconds = null, string? script = null) =>
        RunExclusiveAsync($"{kind} capture", waitForKeys: kind != CaptureKind.FullScreen, delaySeconds, async () =>
        {
            MacLog.Info("capture", $"{kind} selection: {(script is null ? "interactive" : "explicit repeat/script")}.");
            var frontmost = MacShell.FrontmostAppName();
            var temporary = _paths.NewTemporaryCapturePath();
            var request = new CaptureRequest(kind, temporary, PlaySound: !_settings.MuteSounds, _settings.IncludeWindowShadow, _settings.ConfirmSelectionWithEnter)
            {
                Script = script,
            };
            var result = await _engine.CaptureAsync(request);
            switch (result.Outcome)
            {
                case CaptureOutcome.Captured:
                    var source = kind switch { CaptureKind.Window => CaptureSource.Window, CaptureKind.FullScreen => CaptureSource.FullScreen, _ => CaptureSource.Area };
                    await FinishCaptureAsync(result.FilePath!, frontmost, source, result.Area);
                    break;
                case CaptureOutcome.Cancelled:
                    MacLog.Info("capture", $"{kind} capture cancelled.");
                    break;
                case CaptureOutcome.Failed:
                    MacLog.Warn("capture", $"{kind} capture failed: {result.Error}");
                    NoticeWindow.Show("The screenshot didn't work", result.Error ?? "macOS did not return an image.");
                    break;
            }
        });

    /// <summary>Saves, copies and records a finished image, then shows the card (and uploads if set to).</summary>
    private async Task<CaptureOutput> FinishCaptureAsync(string temporaryPng, string? frontmost, CaptureSource? source = null, CaptureArea? area = null)
    {
        _clipboardLinks.NewCapture();
        var capturedAt = DateTime.Now;
        var output = await Task.Run(() => _pipeline.Process(temporaryPng, capturedAt, frontmost));
        output = output with { Source = source, Area = area };
        ShowCard(output);
        if (_settings.ShouldAutoUpload(hasFile: true))
            _ = UploadAsync(output, _card, copyLink: false);
        SendAutomatically(output.FilePath, new OddSnap.Services.Destinations.DestinationCaptureInfo(output.Width, output.Height, frontmost), _card);
        return output;
    }

    /// <summary>
    /// Runs one capture or tool at a time: checks Screen Recording, closes the last card, waits out
    /// the chosen delay and, for shortcut-started selections, waits for the keys to come up.
    /// </summary>
    private async Task RunExclusiveAsync(string name, bool waitForKeys, int? delaySeconds, Func<Task> body)
    {
        if (_busy)
            return;
        _busy = true;
        _clipboardLinks.NewCapture();
        try
        {
            if (!EnsureScreenRecording())
                return;

            _card?.Close();
            CloseMenuBarPanel();
            var delay = delaySeconds ?? _settings.CaptureDelaySeconds;
            if (delay > 0)
            {
                MacLog.Info("capture", $"{name} in {delay} seconds.");
                await Task.Delay(TimeSpan.FromSeconds(delay));
            }

            // A shortcut fires while its keys are still down. Held Option or Shift would change
            // how the selection behaves, so wait (briefly) for them to come up first.
            if (waitForKeys)
                await Task.Run(() => ModifierKeys.WaitUntilReleased(TimeSpan.FromMilliseconds(1500)));
            MacLog.Info("capture", $"Starting {name}.");
            await body();
        }
        catch (Exception ex)
        {
            MacLog.Error("capture", ex, $"{name} failed.");
            NoticeWindow.Show("That didn't work", ex.Message);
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

    private void ShowCard(CaptureOutput output) => ShowCardWindow(output);

    private Window ShowCardWindow(CaptureOutput output)
    {
        _card?.Close();
        var manualUpload = CardUploadTitle();
        var hold = HoldCacheFile(output.FilePath);
        _card = new CaptureCardWindow(this, output, _settings.AfterCapture, manualUpload);
        _card.Closed += (_, _) =>
        {
            _card = null;
            hold.Dispose();
        };
        _card.ShowNear();
        return _card;
    }

    private void ShowCardForFile(string path)
    {
        var output = LoadExisting(path);
        if (output is not null)
            ShowCard(output);
    }

    // ── Uploads ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// What the card's Upload button says, or null for no button: the single upload setting when
    /// it isn't automatic, and any cloud destinations (the button then offers a choice).
    /// </summary>
    internal string? CardUploadTitle()
    {
        var legacy = _settings.ImageUploadDestination != UploadDestination.None && !_settings.ShouldAutoUpload(hasFile: true);
        var count = Connections.Count + (legacy ? 1 : 0);
        return count switch
        {
            0 => null,
            1 when legacy => UploadTargetName(_settings.ImageUploadDestination),
            1 => Connections[0].DisplayName,
            _ => "",
        };
    }

    /// <summary>The destination's name as people know it.</summary>
    internal static string UploadTargetName(UploadDestination destination) =>
        destination == UploadDestination.TempHosts ? "a free public host" : UploadService.GetName(destination);

    /// <summary>
    /// Uploads a capture with the shared Windows upload service, then copies the link and records
    /// it in history, the way the Windows app does.
    /// </summary>
    public async Task UploadAsync(CaptureOutput output, CaptureCardWindow? card, bool copyLink = true)
    {
        var clipboardTicket = _clipboardLinks.Begin(copyLink && _settings.AfterCapture != AfterCaptureAction.PreviewOnly);
        using var hold = HoldCacheFile(output.FilePath);
        var destination = _settings.ImageUploadDestination;
        if (destination == UploadDestination.None)
            return;
        var target = UploadTargetName(destination);
        var uploadSettings = _settings.ImageUploadSettings;
        bool CardOpen() => card is { IsVisible: true };

        var (preparedSettings, configurationError) = await UploadSettingsForAsync(destination, uploadSettings);
        uploadSettings = preparedSettings;
        if (configurationError is not null)
        {
            _history.SetUpload(output.FilePath, null, target, configurationError);
            if (CardOpen())
                card!.ShowUploadFailed("Upload isn't set up yet: " + configurationError);
            return;
        }

        if (CardOpen())
            card!.ShowUploading(target);

        UploadResult result;
        try
        {
            var path = output.FilePath;
            result = await Task.Run(() => UploadService.UploadAsync(path, destination, uploadSettings));
        }
        catch (Exception ex)
        {
            MacLog.Error("upload", ex, "Upload failed.");
            result = new UploadResult { Error = ex.Message };
        }

        if (result.Success)
        {
            var provider = string.IsNullOrWhiteSpace(result.ProviderName) ? target : result.ProviderName;
            _history.SetUpload(output.FilePath, result.Url, provider, null);
            var copied = _clipboardLinks.TryCopy(clipboardTicket, result.Url, _settings.AfterCapture != AfterCaptureAction.PreviewOnly);
            if (CardOpen())
                card!.ShowUploaded(result.Url, copied);
            MacLog.Info("upload", $"Uploaded to {provider}.");
        }
        else
        {
            _history.SetUpload(output.FilePath, null, target, result.Error);
            if (CardOpen())
                card!.ShowUploadFailed("Upload failed: " + result.Error);
        }
    }

    public void OpenEditor(CaptureOutput output) => OpenEditorWindow(output);

    public Window OpenEditorWindow(CaptureOutput output)
    {
        // Held before the card closes, so a cache-only capture survives the hand-over.
        var hold = HoldCacheFile(output.FilePath);
        _card?.Close();
        var editor = new EditorWindow(this, output);
        editor.Closed += (_, _) => hold.Dispose();
        MacShell.ActivateApp();
        editor.Show();
        editor.Activate();
        return editor;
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

    public Window ShowSettings(string? page = null)
    {
        if (_settingsWindow is { IsVisible: true })
        {
            MacShell.ActivateApp();
            _settingsWindow.Activate();
            return _settingsWindow;
        }

        _settingsWindow = new SettingsWindow(this, page);
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            RegisterHotkeys();
        };
        MacShell.ActivateApp();
        _settingsWindow.Show();
        _settingsWindow.Activate();
        return _settingsWindow;
    }

    public void ShowHistory() => ShowHistoryWindow();

    public Window ShowHistoryWindow()
    {
        if (_historyWindow is { IsVisible: true })
        {
            MacShell.ActivateApp();
            _historyWindow.Activate();
            return _historyWindow;
        }

        _historyWindow = new HistoryWindow(this);
        _historyWindow.Closed += (_, _) => _historyWindow = null;
        MacShell.ActivateApp();
        _historyWindow.Show();
        _historyWindow.Activate();
        return _historyWindow;
    }

    public void ShowAbout() => ShowAboutWindow();

    public Window ShowAboutWindow()
    {
        if (_aboutWindow is { IsVisible: true })
        {
            MacShell.ActivateApp();
            _aboutWindow.Activate();
            return _aboutWindow;
        }

        _aboutWindow = new AboutWindow();
        _aboutWindow.Closed += (_, _) => _aboutWindow = null;
        MacShell.ActivateApp();
        _aboutWindow.Show();
        _aboutWindow.Activate();
        return _aboutWindow;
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

    /// <summary>
    /// Updates the menu's shortcuts and delay ticks in place. The menu itself is never replaced:
    /// Avalonia's macOS menu bridge throws when a tray icon is handed a new menu.
    /// </summary>
    private void RefreshTrayMenu()
    {
        SendMenuState();
        if (_recordMenuItem is not null)
            _recordMenuItem.Header = RecordTitle(_settings.RecordingFormat, _recording is not null);
        foreach (var action in HotkeyCatalog.All)
        {
            if (_captureMenuItems.TryGetValue(action.Id, out var item))
                item.Gesture = _settings.GetHotkey(action) is { } combo ? ToGesture(combo) : null;
        }

        foreach (var (seconds, item) in _delayMenuItems)
            item.IsChecked = _settings.CaptureDelaySeconds == seconds;
    }

    private NativeMenu BuildMenu()
    {
        var menu = new NativeMenu();
        menu.Add(CaptureItem(HotkeyCatalog.CaptureArea, CaptureKind.Area));
        menu.Add(CaptureItem(HotkeyCatalog.CaptureWindow, CaptureKind.Window));
        menu.Add(CaptureItem(HotkeyCatalog.CaptureFullScreen, CaptureKind.FullScreen));
        menu.Add(ActionItem(HotkeyCatalog.ScrollingCapture, () => _ = ScrollingCaptureAsync()));
        _recordMenuItem = ActionItem(HotkeyCatalog.RecordScreen, () => _ = ToggleRecordingAsync());
        _recordMenuItem.Header = RecordTitle(_settings.RecordingFormat, _recording is not null);
        menu.Add(_recordMenuItem);
        var tools = new NativeMenu();
        tools.Add(ActionItem(HotkeyCatalog.RecognizeText, () => _ = RecognizeTextAsync()));
        tools.Add(ActionItem(HotkeyCatalog.ScanCode, () => _ = ScanCodeAsync()));
        tools.Add(ActionItem(HotkeyCatalog.PickColor, () => _ = PickColorAsync()));
        tools.Add(ActionItem(HotkeyCatalog.Ruler, () => _ = RulerAsync()));
        tools.Add(ActionItem(HotkeyCatalog.Sticker, () => _ = StickerFromSelectionAsync()));
        tools.Add(ActionItem(HotkeyCatalog.Upscale, () => _ = UpscaleFromSelectionAsync()));
        menu.Add(new NativeMenuItem(L.T("Tools")) { Menu = tools });
        menu.Add(DelayMenu());
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(Item(L.T("History") + "…", ShowHistory));
        menu.Add(Item(L.T("Open Captures Folder"), OpenCapturesFolder));
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(Item(L.T("Settings") + "…", () => ShowSettings(), new KeyGesture(Key.OemComma, KeyModifiers.Meta)));
        menu.Add(Item(L.T("Check for updates") + "…", () => _ = CheckForUpdatesAsync(userAsked: true)));
        menu.Add(Item(L.T("About"), ShowAbout));
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(Item(L.T("Quit"), Quit, new KeyGesture(Key.Q, KeyModifiers.Meta)));
        return menu;
    }

    /// <summary>A Delay submenu: the chosen wait applies to every capture until changed.</summary>
    private NativeMenuItem DelayMenu()
    {
        var submenu = new NativeMenu();
        foreach (var seconds in MacSettings.DelayChoices)
        {
            var choice = new NativeMenuItem(seconds == 0 ? L.T("No Delay") : string.Format(L.T("{0} Seconds"), seconds))
            {
                ToggleType = NativeMenuItemToggleType.Radio,
                IsChecked = _settings.CaptureDelaySeconds == seconds,
            };
            _delayMenuItems[seconds] = choice;
            var value = seconds;
            choice.Click += (_, _) =>
            {
                var updated = _settings.Clone();
                updated.CaptureDelaySeconds = value;
                ApplySettings(updated);
            };
            submenu.Add(choice);
        }

        return new NativeMenuItem(L.T("Capture delay")) { Menu = submenu };
    }

    private NativeMenuItem CaptureItem(HotkeyAction action, CaptureKind kind) => ActionItem(action, () => _ = CaptureAsync(kind));

    private NativeMenuItem ActionItem(HotkeyAction action, Action onClick)
    {
        var combo = _settings.GetHotkey(action);
        var item = Item(L.T(action.Title), onClick, combo is null ? null : ToGesture(combo));
        _captureMenuItems[action.Id] = item;
        return item;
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

    public void Quit()
    {
        _quitting = true;
        // Update folders stay: an update being installed is copied out of one after this quits.
        Cache.Sweep(includeUpdates: false);
        _desktop.Shutdown();
    }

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
