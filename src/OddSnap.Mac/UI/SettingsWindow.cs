using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using OddSnap.AppModel.Settings;
using OddSnap.Helpers;
using OddSnap.Mac.Capture;
using OddSnap.Mac.Hotkeys;
using OddSnap.Mac.Services;
using OddSnap.Services;

namespace OddSnap.Mac.UI;

/// <summary>
/// Settings, laid out like System Settings: a sidebar of sections with coloured icons, and each
/// section's settings in rounded groups with the label on the left and the control on the right.
/// Changes apply at once (the Mac convention). Labels and descriptions come from the shared
/// OddSnap.AppModel settings catalog wherever the Windows app has the same setting.
/// </summary>
internal sealed class SettingsWindow : Window
{
    private sealed record Page(string Id, string Title, string Symbol, Color Color, Func<IEnumerable<Control>> Build);

    private readonly AppController _controller;
    private readonly Dictionary<string, HotkeyRecorder> _recorders = [];
    private readonly ListBox _sidebar;
    private readonly ScrollViewer _scroller;
    private readonly List<Page> _pages;
    private TextBlock? _permissionStatus;
    private MacSettings _draft;

    public SettingsWindow(AppController controller, string? startPage = null)
    {
        _controller = controller;
        _draft = controller.Settings.Clone();
        Title = L.T("OddSnap Settings");
        Icon = Ui.AppIcon();
        Width = 780;
        Height = 600;
        MinWidth = 660;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.CloseOnCommandW(this);

        _pages =
        [
            new("general", "General", "settings", Color.FromRgb(0x8E, 0x8E, 0x93), GeneralPage),
            new("capture", "Capture", "capture-area", Color.FromRgb(0x0A, 0x84, 0xFF), CapturePage),
            new("saving", "Saving", "open-folder", Color.FromRgb(0x32, 0xAD, 0xE6), SavingPage),
            new("recording", "Recording", "record-screen", Color.FromRgb(0xFF, 0x3B, 0x30), RecordingPage),
            new("tools", "Tools", "tools", Color.FromRgb(0xAF, 0x52, 0xDE), ToolsPage),
            new("uploads", "Uploads", "upload", Color.FromRgb(0x34, 0xC7, 0x59), UploadsPage),
            new("shortcuts", "Shortcuts", "keyboard", Color.FromRgb(0x63, 0x63, 0x66), ShortcutsPage),
            new("privacy", "Privacy", "lock", Color.FromRgb(0x0A, 0x84, 0xFF), PrivacyPage),
        ];

        _sidebar = new ListBox
        {
            ItemsSource = _pages,
            Background = Brushes.Transparent,
            ItemTemplate = new FuncDataTemplate<Page>((page, _) =>
            {
                var label = new TextBlock { Text = L.T(page.Title), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                var icon = Ui.SidebarIcon(_controller.SymbolPath(page.Symbol), page.Color);
                row.Children.Add(icon);
                label.Margin = new Thickness(9, 0, 0, 0);
                Grid.SetColumn(label, 1);
                row.Children.Add(label);
                return row;
            }),
        };
        _sidebar.SelectionChanged += (_, _) => ShowPage();
        var sidebarHost = Ui.Themed(new Border
        {
            Width = 196,
            Padding = new Thickness(8, 12),
            Child = _sidebar,
        }, Border.BackgroundProperty, "OsSidebarBrush");

        _scroller = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var root = new DockPanel();
        DockPanel.SetDock(sidebarHost, Dock.Left);
        root.Children.Add(sidebarHost);
        root.Children.Add(_scroller);
        Content = root;

        Activated += (_, _) => RefreshPermission();
        // A text field saves when it loses focus; move focus away before leaving, so nothing typed is lost.
        Closing += (_, _) => _sidebar.Focus();
        _sidebar.SelectedIndex = Math.Max(0, _pages.FindIndex(p => p.Id == startPage));
    }

    private void ShowPage()
    {
        if (_sidebar.SelectedItem is not Page page)
            return;
        _sidebar.Focus();
        _recorders.Clear();
        var content = new StackPanel { Margin = new Thickness(26, 20, 26, 16) };
        content.Children.Add(Ui.PageTitle(page.Title));
        foreach (var part in page.Build())
            content.Children.Add(part);
        _scroller.Content = content;
        _scroller.Offset = default;
        RefreshShortcutStatus();
        RefreshPermission();
    }

    private void Rebuild() => ShowPage();

    private void Change(Action<MacSettings> update)
    {
        update(_draft);
        _controller.ApplySettings(_draft.Clone());
        _draft = _controller.Settings.Clone();
        RefreshShortcutStatus();
    }

    // ── Pages ───────────────────────────────────────────────────────────────────

    private IEnumerable<Control> GeneralPage()
    {
        var styles = new[] { MacMenuStyle.Panel, MacMenuStyle.Menu, MacMenuStyle.IconBar };
        var languages = new List<(string Value, string Label)> { ("", L.T("Same as the Mac")) };
        languages.AddRange(L.LanguageCodes.Select(c => (c, L.NativeName(c))));
        yield return Ui.Group(null, null,
            Ui.SettingRow(L.T("Menu style"), "How the menu bar icon opens. The card after each capture follows the same style.",
                Ui.Popup([L.T("Panel"), L.T("Menu"), L.T("Icon bar")], Array.IndexOf(styles, _draft.MenuStyle), i => Change(s => s.MenuStyle = styles[i]), 150, "Menu style")),
            Ui.SettingRow(L.T("Interface language"), "Text the Windows translations don't cover stays in English. Reopen windows to see the change.",
                Ui.Popup(languages.Select(l => l.Label).ToList(), languages.FindIndex(l => l.Value == _draft.Language), i =>
                {
                    Change(s => s.Language = languages[i].Value);
                    L.Use(languages[i].Value);
                }, 180, "Interface language")));

        var login = _controller.LoginStatus;
        yield return Ui.Group(null, "Updates come from the Mac releases of anthonyonazure/odd-snap, and only when signed with OddSnap's release key.",
            login == Platform.LoginItemStatus.Unavailable
                ? Ui.NoteRow(Ui.Caption("Open at login needs OddSnap to run from OddSnap.app."))
                : Ui.SettingRow(L.T("Open at login"), "Also in System Settings, General, Login Items.",
                    Ui.Switch(login is Platform.LoginItemStatus.Enabled or Platform.LoginItemStatus.RequiresApproval, v => _controller.SetOpenAtLogin(v), "Open at login")),
            Ui.SettingRow(L.T("Automatically check for updates"), "Once a day.",
                Ui.Switch(_draft.AutoCheckForUpdates, v => Change(s => s.AutoCheckForUpdates = v), "Automatically check for updates")),
            Ui.SettingRow(L.T("Check for updates now"), null, Ui.Button("Check Now", () => _ = _controller.CheckForUpdatesAsync(userAsked: true))));
    }

    private IEnumerable<Control> CapturePage()
    {
        var delays = MacSettings.DelayChoices;
        var release = MacSettings.ReleaseDelayChoices;
        yield return Ui.Group(null, null,
            Ui.SettingRow("Capture delay", "Time to open a menu or hover something before the capture. Also in the menu bar.",
                Ui.Popup(delays.Select(c => c == 0 ? L.T("No delay") : $"{c} {L.T("seconds")}").ToList(), delays.ToList().IndexOf(_draft.CaptureDelaySeconds),
                    i => Change(s => s.CaptureDelaySeconds = delays[i]), 130, "Capture delay")),
            Ui.SettingRow("When you let go of the mouse", "After dragging an area. Moving the mouse well away or pressing a key during the pause keeps the box and says so; click it or press Return to capture.",
                Ui.Popup(release.Select(v => v switch { 0 => "Capture at once", -1 => "Wait for Return", _ => $"Capture after {v / 1000.0:0.#} s" }).ToList(),
                    release.ToList().IndexOf(_draft.ReleaseCaptureDelayMs), i => Change(s => s.ReleaseCaptureDelayMs = release[i]), 170, "When you let go of the mouse")),
            Ui.SettingRow("Play the shutter sound", null, Ui.Switch(!_draft.MuteSounds, v => Change(s => s.MuteSounds = !v), "Play the shutter sound")),
            Ui.SettingRow("Include the window's shadow", "Window captures keep the soft shadow macOS draws around windows.",
                Ui.Switch(_draft.IncludeWindowShadow, v => Change(s => s.IncludeWindowShadow = v), "Include the window's shadow")));

        var after = new[] { AfterCaptureAction.PreviewAndCopy, AfterCaptureAction.CopyToClipboard, AfterCaptureAction.PreviewOnly };
        var placements = new[] { CardPlacement.UnderCapture, CardPlacement.Corner };
        yield return Ui.Group("After a capture", null,
            Ui.SettingRow(Definition("after_capture")?.Label ?? "After capture", "The card shows a preview and the next steps, and closes on its own.",
                Ui.Popup(["Copy and show the card", "Copy only", "Show the card only"], Array.IndexOf(after, _draft.AfterCapture),
                    i => Change(s => s.AfterCapture = after[i]), 190, "After capture")),
            Ui.SettingRow("Where the card appears", "Under the capture when there is room (above it otherwise), or always in the corner of the main display.",
                Ui.Popup(["Under the capture", "In the corner"], Array.IndexOf(placements, _draft.CardPlacement),
                    i => Change(s => s.CardPlacement = placements[i]), 170, "Where the card appears")),
            ToggleRow("save_history", _draft.SaveHistory, v => Change(s => s.SaveHistory = v)));

        // Every action the card offers, each with a switch to show or hide it.
        yield return Ui.Group("On the card", "The actions the card after a capture offers. Turn off the ones you don't use. Upload appears when an upload destination is set.",
            AfterCaptureActions.All.Select(action => (Control)Ui.SettingRow(L.T(action.Title), action.Description,
                Ui.Switch(!_draft.HiddenCardActions.Contains(action.Id), on => Change(s =>
                {
                    s.HiddenCardActions.Remove(action.Id);
                    if (!on)
                        s.HiddenCardActions.Add(action.Id);
                }), action.Title))).ToArray());
    }

    private IEnumerable<Control> SavingPage()
    {
        var folder = Ui.Caption(_draft.SaveDirectory);
        var choose = Ui.Button("Choose…", async () =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Save Captures To", AllowMultiple = false });
            var selected = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
            if (selected is null)
                return;
            folder.Text = selected;
            Change(s => s.SaveDirectory = selected);
        });

        var options = (Definition("capture_format")?.Options ?? []).Where(o => o.Value is "png" or "jpeg").ToList();
        if (options.Count == 0)
            options = [new("png", "PNG"), new("jpeg", "JPEG")];
        var quality = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 100,
            Value = _draft.JpegQuality,
            Increment = 5,
            FormatString = "0",
            Width = 110,
            IsVisible = _draft.CaptureImageFormat == MacImageFormat.Jpeg,
        };
        ToolTip.SetTip(quality, "JPEG quality");
        Avalonia.Automation.AutomationProperties.SetName(quality, "JPEG quality");
        quality.ValueChanged += (_, _) => Change(s => s.JpegQuality = (int)(quality.Value ?? 85));
        var format = Ui.Popup(options.Select(o => o.Label).ToList(), options.FindIndex(o => o.Value == (_draft.CaptureImageFormat == MacImageFormat.Jpeg ? "jpeg" : "png")), i =>
        {
            var jpeg = options[i].Value == "jpeg";
            quality.IsVisible = jpeg;
            Change(s => s.CaptureImageFormat = jpeg ? MacImageFormat.Jpeg : MacImageFormat.Png);
        }, 100, "Image format");

        var template = new TextBox { Text = _draft.FileNameTemplate };
        Avalonia.Automation.AutomationProperties.SetName(template, "File name");
        var example = Ui.Caption("");
        void UpdateExample() => example.Text = "Example: " + FileNameTemplate.FormatExample(template.Text ?? "") + ImageFiles.Extension(_draft.CaptureImageFormat) +
                                               ". Placeholders: {year} {month} {day} {hour} {min} {sec} {ms} {w} {h} {process} {rand}.";
        UpdateExample();
        template.LostFocus += (_, _) => Change(s => s.FileNameTemplate = template.Text ?? "");
        template.TextChanged += (_, _) => UpdateExample();
        var templateRow = new StackPanel { Spacing = 5, Margin = new Thickness(12, 9) };
        templateRow.Children.Add(new TextBlock { Text = L.T(Definition("filename_template")?.Label ?? "File name") });
        templateRow.Children.Add(template);
        templateRow.Children.Add(example);

        yield return Ui.Group(null, null,
            ToggleRow("save_to_file", _draft.SaveToFile, v => Change(s => s.SaveToFile = v)),
            Ui.LiveSettingRow(Definition("save_directory")?.Label ?? "Save folder", folder, choose),
            ToggleRow("monthly_folders", _draft.SaveInMonthlyFolders, v => Change(s => s.SaveInMonthlyFolders = v)),
            Ui.SettingRow(Definition("capture_format")?.Label ?? "Image format", null, Ui.Row(format, quality)),
            templateRow);
    }

    private IEnumerable<Control> RecordingPage()
    {
        var formats = new[] { MacRecordingFormat.MP4, MacRecordingFormat.GIF };
        int[] fps = [15, 24, 30, 60];
        int[] gifFps = [8, 12, 15, 24];
        int[] gifWidths = [480, 720, 960, 1280];
        yield return Ui.Group(null, null,
            Ui.SettingRow("Record as", "Video keeps sound. A GIF is silent and loops. Any video can become a GIF later, from its card or from History.",
                Ui.Popup(["Video (MP4)", "GIF"], Array.IndexOf(formats, _draft.RecordingFormat), i => Change(s => s.RecordingFormat = formats[i]), 130, "Record as")),
            Ui.SettingRow(Definition("recording_fps")?.Label ?? "Frame rate", null,
                Ui.Popup(fps.Select(f => $"{f} fps").ToList(), Array.IndexOf(fps, _draft.RecordingFps), i => Change(s => s.RecordingFps = fps[i]), 100, "Frame rate")),
            ToggleRow("record_desktop_audio", _draft.RecordDesktopAudio, v => Change(s => s.RecordDesktopAudio = v)),
            ToggleRow("record_microphone", _draft.RecordMicrophone, v => Change(s => s.RecordMicrophone = v)));
        yield return Ui.Group("GIF", "Long recordings get fewer frames a second, then a smaller size, so the GIF fits in memory. One longer than about a minute and a half stays a video.",
            Ui.SettingRow("GIF frame rate", null,
                Ui.Popup(gifFps.Select(f => $"{f} fps").ToList(), Array.IndexOf(gifFps, _draft.GifFps), i => Change(s => s.GifFps = gifFps[i]), 100, "GIF frame rate")),
            Ui.SettingRow("GIF width", null,
                Ui.Popup(gifWidths.Select(w => $"{w} px").ToList(), Array.IndexOf(gifWidths, _draft.GifMaxWidth), i => Change(s => s.GifMaxWidth = gifWidths[i]), 100, "GIF width")));
    }

    private IEnumerable<Control> ToolsPage()
    {
        var languages = new TextBox { Text = _draft.OcrLanguages, Watermark = "Detect automatically" };
        Avalonia.Automation.AutomationProperties.SetName(languages, "Recognition languages");
        languages.LostFocus += (_, _) => Change(s => s.OcrLanguages = (languages.Text ?? "").Trim());
        yield return Ui.Group("Text recognition",
            "Text recognition and translation run on this Mac with Apple's own engines; nothing is sent anywhere. Translation needs macOS 26 and the language packs in System Settings, General, Language & Region.",
            Ui.SettingRow("Copy recognized text", "Put the text on the clipboard as soon as it is read.",
                Ui.Switch(_draft.CopyRecognizedText, v => Change(s => s.CopyRecognizedText = v), "Copy recognized text")),
            Ui.StackedRow("Recognition languages", "Leave empty to let macOS detect the language, or list codes such as en-US, de-DE.", languages));

        yield return Ui.Group("Stickers", null,
            Ui.SettingRow("Outline", "A white edge around the cut-out subject.", Ui.Switch(_draft.StickerAddStroke, v => Change(s => s.StickerAddStroke = v), "Sticker outline")),
            Ui.SettingRow("Shadow", "A soft shadow under the sticker.", Ui.Switch(_draft.StickerAddShadow, v => Change(s => s.StickerAddShadow = v), "Sticker shadow")));

        int[] factors = [2, 4];
        yield return Ui.Group("Upscaling",
            "On macOS 26 and later OddSnap uses Apple's on-device super resolution. The first time, macOS downloads its model from Apple; without it, upscaling uses high-quality resampling.",
            Ui.SettingRow("Upscale by", null, Ui.Popup(["2×", "4×"], Array.IndexOf(factors, _draft.UpscaleFactor), i => Change(s => s.UpscaleFactor = factors[i]), 80, "Upscale by")),
            Ui.SettingRow("Allow the model download", null, Ui.Switch(_draft.UpscaleAllowModelDownload, v => Change(s => s.UpscaleAllowModelDownload = v), "Allow the upscaling model download")));

        int[] steps = [20, 60, 120, 200];
        yield return Ui.Group("Scrolling capture", "Scrolling capture scrolls the window for you, which needs the Accessibility switch for OddSnap (see Privacy).",
            Ui.SettingRow("Longest capture", "OddSnap stops sooner when the page stops moving, or when you press Esc.",
                Ui.Popup(steps.Select(s => $"{s} steps").ToList(), Array.IndexOf(steps, _draft.ScrollMaxFrames), i => Change(s => s.ScrollMaxFrames = steps[i]), 110, "Longest capture")));
    }

    private IEnumerable<Control> UploadsPage()
    {
        var destinations = UploadFields.Destinations;
        var status = Ui.Caption("");
        void RefreshStatus()
        {
            var destination = _draft.ImageUploadDestination;
            status.Text = destination == UploadDestination.None
                ? "Captures stay on this Mac."
                : UploadReadiness(destination) is { } error
                    ? "Not ready: " + error
                    : "Ready. After each capture the link is copied.";
        }

        var rows = new List<Control?>
        {
            Ui.SettingRow(Definition("upload_destination")?.Label ?? "Upload destination", null,
                Ui.Popup(destinations.Select(UploadFields.Label).ToList(), destinations.ToList().IndexOf(_draft.ImageUploadDestination), i =>
                {
                    Change(s => s.ImageUploadDestination = destinations[i]);
                    Rebuild();
                }, 220, "Upload destination")),
        };
        if (_draft.ImageUploadDestination != UploadDestination.None)
            rows.Add(ToggleRow("auto_upload_screenshots", _draft.AutoUploadScreenshots, v => Change(s => s.AutoUploadScreenshots = v)));
        if (_draft.ImageUploadDestination == UploadDestination.OneDrive)
            rows.Add(OneDriveAccountRow(RefreshStatus));
        rows.AddRange(UploadFields.For(_draft.ImageUploadDestination)
            // OneDrive signs in instead of taking a pasted token, which would stop working within the hour.
            .Where(f => f.Property.Name != nameof(UploadSettings.OneDriveAccessToken))
            .Select(f => UploadFieldRow(f, RefreshStatus)));
        RefreshStatus();
        status.Margin = new Thickness(10, -12, 10, 18);
        yield return Ui.Group(null, null, rows);
        yield return status;
        if (_draft.ImageUploadDestination == UploadDestination.OneDrive || UploadFields.For(_draft.ImageUploadDestination).Any(f => f.IsSecret))
        {
            var keychain = Ui.Caption("Passwords, tokens and keys are kept in your macOS Keychain, never in the settings file.");
            keychain.Margin = new Thickness(10, -10, 10, 18);
            yield return keychain;
        }

        var providers = new List<(AiChatProvider Value, string Label)>
        {
            (AiChatProvider.None, L.T("None")),
            (AiChatProvider.ChatGpt, "ChatGPT"),
            (AiChatProvider.Claude, "Claude"),
            (AiChatProvider.Gemini, "Gemini"),
            (AiChatProvider.GoogleLens, "Google Lens"),
        };
        var current = _draft.ImageUploadSettings.AiChatProvider == AiChatProvider.ClaudeOpus ? AiChatProvider.Claude : _draft.ImageUploadSettings.AiChatProvider;
        var hosts = UploadFields.Destinations.Where(d => d is not UploadDestination.None)
            .Select(d => (Value: d, Label: d == UploadDestination.TempHosts ? "Ask each time" : UploadFields.Label(d))).ToList();
        yield return Ui.Group("AI redirect",
            "From the capture card. ChatGPT, Claude and Gemini open with the capture on the clipboard to paste. Google Lens needs the capture online: it uploads only to the host chosen here, or asks first and uses a temporary public host.",
            Ui.SettingRow("Open captures in", null,
                Ui.Popup(providers.Select(p => p.Label).ToList(), providers.FindIndex(p => p.Value == current), i => Change(s => s.ImageUploadSettings.AiChatProvider = providers[i].Value), 150, "AI redirect")),
            Ui.SettingRow("Google Lens upload host", null,
                Ui.Popup(hosts.Select(h => h.Label).ToList(), hosts.FindIndex(h => h.Value == UploadService.NormalizeAiChatUploadDestination(_draft.ImageUploadSettings.AiChatUploadDestination)),
                    i => Change(s => s.ImageUploadSettings.AiChatUploadDestination = hosts[i].Value), 190, "Google Lens upload host")));
    }

    private IEnumerable<Control> ShortcutsPage()
    {
        yield return Ui.Group(null, "Click a shortcut, then press the new keys. Delete clears it and Esc keeps the old one. Each shortcut needs Control or Command.",
            HotkeyCatalog.All.Select(ShortcutRow));
    }

    private IEnumerable<Control> PrivacyPage()
    {
        _permissionStatus = Ui.Caption("");
        yield return Ui.Group(null, "macOS applies a new Screen Recording permission after OddSnap reopens.",
            Ui.LiveSettingRow("Screen & System Audio Recording", _permissionStatus, Ui.Button("Open System Settings", _controller.Permission.OpenSystemSettings)),
            Ui.SettingRow("Accessibility", "Needed only for scrolling capture, which scrolls the window for you.",
                Ui.Button("Open System Settings", () => Platform.MacShell.Open("x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility"))));
    }

    private void RefreshPermission()
    {
        if (_permissionStatus is null)
            return;
        _permissionStatus.Text = _controller.Permission.IsGranted()
            ? "Allowed."
            : "Not allowed yet. OddSnap asks the first time you capture.";
    }

    // ── Rows ────────────────────────────────────────────────────────────────────

    private static SettingDefinition? Definition(string key) =>
        SettingsSchemaCatalog.Pages.SelectMany(p => p.Sections).SelectMany(s => s.Items).FirstOrDefault(i => i.Key == key);

    /// <summary>A switch row named and explained by the shared settings catalog.</summary>
    private static Control ToggleRow(string key, bool value, Action<bool> onChange)
    {
        var definition = Definition(key);
        var label = definition?.Label ?? key;
        return Ui.SettingRow(label, definition?.Description, Ui.Switch(value, onChange, label));
    }

    /// <summary>Why uploads to <paramref name="destination"/> can't start yet, or null when they can.</summary>
    private string? UploadReadiness(UploadDestination destination) =>
        destination == UploadDestination.OneDrive
            ? _controller.OneDrive.IsSignedIn || !string.IsNullOrWhiteSpace(_draft.ImageUploadSettings.OneDriveAccessToken) ? null : "sign in to OneDrive above."
            : UploadService.GetConfigurationError(destination, _draft.ImageUploadSettings);

    /// <summary>OneDrive: who is signed in, with Sign In or Sign Out. Signing in opens Microsoft's page in the browser.</summary>
    private Control OneDriveAccountRow(Action onChanged)
    {
        var oneDrive = _controller.OneDrive;
        var caption = Ui.Caption("");
        var button = Ui.Button("", () => { });
        CancellationTokenSource? waiting = null;
        void Show()
        {
            caption.Text = !OneDriveSignIn.Available
                ? "OneDrive sign-in isn't set up in this build yet."
                : oneDrive.IsSignedIn
                    ? "Signed in as " + (oneDrive.AccountName ?? "a personal Microsoft account") + ". Uploads get a link anyone with it can open."
                    : "Sign in with your personal Microsoft account. Uploads go to a folder in your OneDrive and get a link anyone with it can open.";
            button.Content = oneDrive.IsSignedIn ? "Sign Out" : "Sign In…";
            Avalonia.Automation.AutomationProperties.SetName(button, oneDrive.IsSignedIn ? "Sign out of OneDrive" : "Sign in to OneDrive");
            button.IsEnabled = OneDriveSignIn.Available;
        }

        button.Click += async (_, _) =>
        {
            if (oneDrive.IsSignedIn)
            {
                oneDrive.SignOut();
                MacLog.Info("upload", "Signed out of OneDrive.");
                Show();
                onChanged();
                return;
            }

            if (waiting is not null)
            {
                waiting.Cancel();
                return;
            }

            waiting = new CancellationTokenSource();
            caption.Text = "Finish signing in in your browser. Click Cancel to stop.";
            button.Content = "Cancel";
            Avalonia.Automation.AutomationProperties.SetName(button, "Cancel OneDrive sign-in");
            var problem = await oneDrive.SignInAsync(Platform.MacShell.Open, waiting.Token);
            waiting.Dispose();
            waiting = null;
            MacLog.Info("upload", problem is null ? "Signed in to OneDrive." : "OneDrive sign-in did not finish: " + problem);
            Show();
            if (problem is not null)
                caption.Text = problem;
            onChanged();
        };
        Closed += (_, _) => waiting?.Cancel();
        Show();
        return Ui.LiveSettingRow("OneDrive account", caption, button);
    }

    private Control UploadFieldRow(UploadField field, Action onSaved)
    {
        Control editor;
        if (field.IsNumber)
        {
            var number = new NumericUpDown
            {
                Minimum = 0,
                Maximum = 65535,
                FormatString = "0",
                Value = (int)(field.Property.GetValue(_draft.ImageUploadSettings) ?? 0),
                Width = 120,
            };
            Avalonia.Automation.AutomationProperties.SetName(number, field.Label);
            number.LostFocus += (_, _) =>
            {
                Change(s => field.Property.SetValue(s.ImageUploadSettings, (int)(number.Value ?? 0)));
                onSaved();
            };
            editor = number;
        }
        else if (field.IsSecret)
        {
            editor = SecretEditor(field, onSaved);
        }
        else
        {
            var multiline = field.Property.Name == nameof(UploadSettings.CustomHeaders);
            var box = new TextBox
            {
                Text = field.Property.GetValue(_draft.ImageUploadSettings) as string ?? "",
                Width = 220,
                AcceptsReturn = multiline,
                TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                MinHeight = multiline ? 54 : 24,
            };
            Avalonia.Automation.AutomationProperties.SetName(box, field.Label);
            box.LostFocus += (_, _) =>
            {
                Change(s => field.Property.SetValue(s.ImageUploadSettings, (box.Text ?? "").Trim()));
                onSaved();
            };
            editor = box;
        }

        return Ui.SettingRow(field.Label, null, editor);
    }

    /// <summary>
    /// A secret is never loaded back into a text box, where accessibility tools could read it.
    /// The box stays empty and says whether a value is saved; typing replaces it, Remove deletes it.
    /// </summary>
    private Control SecretEditor(UploadField field, Action onSaved)
    {
        bool Saved() => !string.IsNullOrEmpty(field.Property.GetValue(_draft.ImageUploadSettings) as string);
        var box = new TextBox { PasswordChar = '•', Width = 150 };
        Avalonia.Automation.AutomationProperties.SetName(box, field.Label);
        var remove = Ui.Button("Remove", () => { });
        void Refresh()
        {
            box.Watermark = Saved() ? "Saved in Keychain" : "Not set";
            remove.IsVisible = Saved();
        }

        remove.Click += (_, _) =>
        {
            Change(s => field.Property.SetValue(s.ImageUploadSettings, ""));
            Refresh();
            onSaved();
        };
        box.LostFocus += (_, _) =>
        {
            var value = (box.Text ?? "").Trim();
            if (value.Length == 0)
                return;
            Change(s => field.Property.SetValue(s.ImageUploadSettings, value));
            box.Text = "";
            Refresh();
            onSaved();
        };
        Refresh();
        return Ui.Row(box, remove);
    }

    private Control ShortcutRow(HotkeyAction action)
    {
        var recorder = new HotkeyRecorder(action, _draft.GetHotkey(action), combo => HotkeyCatalog.Refusal(combo, action, _draft.GetHotkey));
        recorder.RecordingStarted += _controller.SuspendHotkeys;
        recorder.RecordingEnded += _controller.RegisterHotkeys;
        recorder.ComboChanged += combo => Change(s => s.SetHotkey(action, combo));
        _recorders[action.Id] = recorder;

        var reset = Ui.Button("Default", () =>
        {
            recorder.SetCombo(action.DefaultCombo);
            Change(s => s.SetHotkey(action, action.DefaultCombo));
        }, tip: "Use the default shortcut");
        reset.MinWidth = 0;
        return Ui.LiveSettingRow(L.T(action.Title), recorder.StatusText, Ui.Row(recorder, reset));
    }

    private void RefreshShortcutStatus()
    {
        foreach (var action in HotkeyCatalog.All)
        {
            if (!_recorders.TryGetValue(action.Id, out var recorder))
                continue;
            var combo = _draft.GetHotkey(action);
            var live = combo is null || !_controller.HotkeyRegistered.TryGetValue(action.Id, out var ok) || ok;
            recorder.ShowRegistration(live);
        }
    }
}
