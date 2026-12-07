using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using OddSnap.AppModel.Settings;
using OddSnap.Helpers;
using OddSnap.Mac.Hotkeys;
using OddSnap.Mac.Services;
using OddSnap.Services;

namespace OddSnap.Mac.UI;

/// <summary>
/// Settings, applied as soon as they change (the Mac convention). Labels and descriptions come
/// from the shared OddSnap.AppModel settings catalog wherever the Windows app has the same
/// setting, so both apps describe them the same way.
/// </summary>
internal sealed class SettingsWindow : Window
{
    private readonly AppController _controller;
    private readonly Dictionary<string, HotkeyRecorder> _recorders = [];
    private readonly TextBlock _permissionStatus;
    private MacSettings _draft;

    public SettingsWindow(AppController controller)
    {
        _controller = controller;
        _draft = controller.Settings.Clone();
        Title = "OddSnap Settings";
        Icon = Ui.AppIcon();
        Width = 560;
        Height = 680;
        MinWidth = 480;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var panel = new StackPanel { Margin = new Thickness(22, 12, 22, 22), Spacing = 8 };

        // Saving
        panel.Children.Add(Ui.Section("Saving"));
        panel.Children.Add(Toggle("save_to_file", _draft.SaveToFile, v => Change(s => s.SaveToFile = v)));
        panel.Children.Add(FolderPicker());
        panel.Children.Add(Toggle("monthly_folders", _draft.SaveInMonthlyFolders, v => Change(s => s.SaveInMonthlyFolders = v)));
        panel.Children.Add(FormatChoice());
        panel.Children.Add(TemplateEditor());

        // After capture
        panel.Children.Add(Ui.Section("After a capture"));
        panel.Children.Add(AfterCaptureChoice());
        panel.Children.Add(Toggle("save_history", _draft.SaveHistory, v => Change(s => s.SaveHistory = v)));

        // Capture
        panel.Children.Add(Ui.Section("Capture"));
        panel.Children.Add(Toggle("Play the shutter sound", "macOS's own screenshot sound when a capture is taken.", !_draft.MuteSounds, v => Change(s => s.MuteSounds = !v)));
        panel.Children.Add(Toggle("Include the window's shadow", "Window captures keep the soft shadow macOS draws around windows.", _draft.IncludeWindowShadow, v => Change(s => s.IncludeWindowShadow = v)));
        panel.Children.Add(DelayChoice());

        // Uploads
        panel.Children.Add(Ui.Section("Uploads"));
        panel.Children.Add(UploadsEditor());

        // Shortcuts
        panel.Children.Add(Ui.Section("Shortcuts"));
        panel.Children.Add(Ui.Caption("Click a shortcut, then press the new keys. Delete clears it, Esc keeps the old one. " +
                                      "Each shortcut needs Control or Command."));
        foreach (var action in HotkeyCatalog.All)
            panel.Children.Add(ShortcutRow(action));

        // Permissions
        panel.Children.Add(Ui.Section("Permissions"));
        _permissionStatus = Ui.Text("");
        var openSettings = Ui.Button("Open System Settings", controller.Permission.OpenSystemSettings);
        panel.Children.Add(_permissionStatus);
        panel.Children.Add(openSettings);
        RefreshPermission();
        Activated += (_, _) => RefreshPermission();

        Content = new ScrollViewer { Content = panel };
    }

    private void Change(Action<MacSettings> update)
    {
        update(_draft);
        _controller.ApplySettings(_draft.Clone());
        _draft = _controller.Settings.Clone();
        RefreshShortcutStatus();
    }

    private void RefreshPermission()
    {
        _permissionStatus.Text = _controller.Permission.IsGranted()
            ? "Screen Recording: allowed."
            : "Screen Recording: not allowed yet. OddSnap asks the first time you capture.";
    }

    // ── Rows ────────────────────────────────────────────────────────────────────

    private static SettingDefinition? Definition(string key) =>
        SettingsSchemaCatalog.Pages.SelectMany(p => p.Sections).SelectMany(s => s.Items).FirstOrDefault(i => i.Key == key);

    private static Control Toggle(string key, bool value, Action<bool> onChange)
    {
        var definition = Definition(key);
        return Toggle(definition?.Label ?? key, definition?.Description, value, onChange);
    }

    private static Control Toggle(string label, string? description, bool value, Action<bool> onChange)
    {
        var box = new CheckBox { Content = label, IsChecked = value };
        box.IsCheckedChanged += (_, _) => onChange(box.IsChecked == true);
        return description is null ? box : Ui.Column(0, box, Indented(Ui.Caption(description)));
    }

    private static Control Indented(Control control)
    {
        control.Margin = new Thickness(28, 0, 0, 0);
        return control;
    }

    private Control FolderPicker()
    {
        var definition = Definition("save_directory");
        var path = new TextBox { Text = _draft.SaveDirectory, IsReadOnly = true, MinWidth = 300 };
        var choose = Ui.Button("Choose…", async () =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Save Captures To",
                AllowMultiple = false,
            });
            var selected = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
            if (selected is null)
                return;
            path.Text = selected;
            Change(s => s.SaveDirectory = selected);
        });
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(choose, Dock.Right);
        choose.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(choose);
        row.Children.Add(path);
        return Ui.Column(4, Ui.Text(definition?.Label ?? "Save folder"), row, Ui.Caption(definition?.Description ?? ""));
    }

    private Control FormatChoice()
    {
        var definition = Definition("capture_format");
        var options = (definition?.Options ?? [])
            .Where(o => o.Value is "png" or "jpeg")
            .ToList();
        if (options.Count == 0)
            options = [new("png", "PNG"), new("jpeg", "JPEG")];
        var combo = new ComboBox
        {
            ItemsSource = options.Select(o => o.Label).ToList(),
            SelectedIndex = Math.Max(0, options.FindIndex(o => o.Value == (_draft.CaptureImageFormat == MacImageFormat.Jpeg ? "jpeg" : "png"))),
            MinWidth = 140,
        };
        var quality = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 100,
            Value = _draft.JpegQuality,
            Increment = 5,
            FormatString = "0",
            MinWidth = 120,
            IsVisible = _draft.CaptureImageFormat == MacImageFormat.Jpeg,
        };
        ToolTip.SetTip(quality, "JPEG quality");
        combo.SelectionChanged += (_, _) =>
        {
            var jpeg = combo.SelectedIndex >= 0 && options[combo.SelectedIndex].Value == "jpeg";
            quality.IsVisible = jpeg;
            Change(s => s.CaptureImageFormat = jpeg ? MacImageFormat.Jpeg : MacImageFormat.Png);
        };
        quality.ValueChanged += (_, _) => Change(s => s.JpegQuality = (int)(quality.Value ?? 85));
        return Ui.Column(4,
            Ui.Text(definition?.Label ?? "Image format"),
            Ui.Row(combo, quality),
            Ui.Caption(definition?.Description ?? ""));
    }

    private Control TemplateEditor()
    {
        var definition = Definition("filename_template");
        var box = new TextBox { Text = _draft.FileNameTemplate, MinWidth = 300 };
        var example = Ui.Caption("");
        void UpdateExample() => example.Text = "Example: " + FileNameTemplate.FormatExample(box.Text ?? "") + ImageFiles.Extension(_draft.CaptureImageFormat);
        UpdateExample();
        box.LostFocus += (_, _) => Change(s => s.FileNameTemplate = box.Text ?? "");
        box.TextChanged += (_, _) => UpdateExample();
        return Ui.Column(4,
            Ui.Text(definition?.Label ?? "File name"),
            box,
            example,
            Ui.Caption("Placeholders: {year} {month} {day} {hour} {min} {sec} {ms} {w} {h} {process} {rand}."));
    }

    private Control DelayChoice()
    {
        var choices = MacSettings.DelayChoices;
        var combo = new ComboBox
        {
            ItemsSource = choices.Select(c => c == 0 ? "No delay" : $"{c} seconds").ToList(),
            SelectedIndex = Math.Max(0, choices.ToList().IndexOf(_draft.CaptureDelaySeconds)),
            MinWidth = 140,
        };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0)
                Change(s => s.CaptureDelaySeconds = choices[combo.SelectedIndex]);
        };
        return Ui.Column(4,
            Ui.Text("Delay before capture"),
            combo,
            Ui.Caption("Time to open a menu or hover something before the capture starts. Also in the menu bar under Delay."));
    }

    private Control AfterCaptureChoice()
    {
        var definition = Definition("after_capture");
        var labels = new[]
        {
            (AfterCaptureAction.CopyToClipboard, "Copy to the clipboard"),
            (AfterCaptureAction.PreviewAndCopy, "Copy to the clipboard and show the capture card"),
            (AfterCaptureAction.PreviewOnly, "Show the capture card only"),
        };
        var combo = new ComboBox
        {
            ItemsSource = labels.Select(l => l.Item2).ToList(),
            SelectedIndex = Array.FindIndex(labels, l => l.Item1 == _draft.AfterCapture),
            MinWidth = 320,
        };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0)
                Change(s => s.AfterCapture = labels[combo.SelectedIndex].Item1);
        };
        return Ui.Column(4,
            Ui.Text(definition?.Label ?? "After capture"),
            combo,
            Ui.Caption("The card shows a preview with Copy, Edit, Save As and Show in Finder. It closes on its own."));
    }

    private Control UploadsEditor()
    {
        var definition = Definition("upload_destination");
        var destinations = UploadFields.Destinations;
        var combo = new ComboBox
        {
            ItemsSource = destinations.Select(UploadFields.Label).ToList(),
            SelectedIndex = Math.Max(0, destinations.ToList().IndexOf(_draft.ImageUploadDestination)),
            MinWidth = 320,
        };
        var auto = Toggle("auto_upload_screenshots", _draft.AutoUploadScreenshots, v => Change(s => s.AutoUploadScreenshots = v));
        var fields = new StackPanel { Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        var status = Ui.Caption("");

        void RefreshStatus()
        {
            var destination = _draft.ImageUploadDestination;
            auto.IsVisible = destination != UploadDestination.None;
            status.Text = destination == UploadDestination.None
                ? "Captures stay on this Mac."
                : UploadService.GetConfigurationError(destination, _draft.ImageUploadSettings) is { } error
                    ? "Not ready: " + error
                    : $"Ready. After each capture the link is copied, like the Windows app.";
        }

        void BuildFields()
        {
            fields.Children.Clear();
            foreach (var field in UploadFields.For(_draft.ImageUploadDestination))
                fields.Children.Add(UploadFieldEditor(field, RefreshStatus));
            if (fields.Children.Count > 0)
                fields.Children.Add(Ui.Caption("Passwords, tokens and keys are kept in your macOS Keychain, never in the settings file."));
            RefreshStatus();
        }

        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex < 0)
                return;
            Change(s => s.ImageUploadDestination = destinations[combo.SelectedIndex]);
            BuildFields();
        };
        BuildFields();

        return Ui.Column(6,
            Ui.Text(definition?.Label ?? "Upload destination"),
            combo,
            auto,
            fields,
            status);
    }

    private Control UploadFieldEditor(UploadField field, Action onSaved)
    {
        var label = new TextBlock { Text = field.Label, Width = 150, VerticalAlignment = VerticalAlignment.Center };
        Control editor;
        if (field.IsNumber)
        {
            var number = new NumericUpDown
            {
                Minimum = 0,
                Maximum = 65535,
                FormatString = "0",
                Value = (int)(field.Property.GetValue(_draft.ImageUploadSettings) ?? 0),
                MinWidth = 140,
            };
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
            var box = new TextBox
            {
                Text = field.Property.GetValue(_draft.ImageUploadSettings) as string ?? "",
                MinWidth = 300,
                AcceptsReturn = field.Property.Name == nameof(UploadSettings.CustomHeaders),
            };
            Avalonia.Automation.AutomationProperties.SetName(box, field.Label);
            box.LostFocus += (_, _) =>
            {
                var value = (box.Text ?? "").Trim();
                Change(s => field.Property.SetValue(s.ImageUploadSettings, value));
                onSaved();
            };
            editor = box;
        }

        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        row.Children.Add(editor);
        return row;
    }

    /// <summary>
    /// A secret is never loaded back into a text box, where accessibility tools could read it.
    /// The box stays empty and says whether a value is saved; typing replaces it, Remove deletes it.
    /// </summary>
    private Control SecretEditor(UploadField field, Action onSaved)
    {
        bool Saved() => !string.IsNullOrEmpty(field.Property.GetValue(_draft.ImageUploadSettings) as string);
        var box = new TextBox { PasswordChar = '•', MinWidth = 220 };
        Avalonia.Automation.AutomationProperties.SetName(box, field.Label);
        var remove = Ui.Button("Remove", () => { });
        void Refresh()
        {
            box.Watermark = Saved() ? "Saved in the Keychain" : "Not set";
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

        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(remove, Dock.Right);
        remove.Margin = new Thickness(6, 0, 0, 0);
        row.Children.Add(remove);
        row.Children.Add(box);
        return row;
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
        });
        var label = new TextBlock { Text = action.Title, VerticalAlignment = VerticalAlignment.Center, Width = 150 };
        var row = Ui.Row(label, recorder, reset);
        return Ui.Column(2, row, Indented(recorder.StatusText));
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

/// <summary>A button that shows a shortcut and, when clicked, records the next key combination.</summary>
internal sealed class HotkeyRecorder : Button
{
    private readonly HotkeyAction _action;
    private readonly Func<HotkeyCombo, string?> _refusal;
    private HotkeyCombo? _combo;
    private bool _recording;

    public HotkeyRecorder(HotkeyAction action, HotkeyCombo? combo, Func<HotkeyCombo, string?> refusal)
    {
        _action = action;
        _combo = combo;
        _refusal = refusal;
        MinWidth = 150;
        HorizontalContentAlignment = HorizontalAlignment.Center;
        StatusText = Ui.Caption("");
        Avalonia.Automation.AutomationProperties.SetName(this, $"{action.Title} shortcut");
        Click += (_, _) => StartRecording();
        LostFocus += (_, _) => StopRecording();
        UpdateText();
    }

    protected override Type StyleKeyOverride => typeof(Button);

    public TextBlock StatusText { get; }
    public event Action? RecordingStarted;
    public event Action? RecordingEnded;
    public event Action<HotkeyCombo?>? ComboChanged;

    public void SetCombo(HotkeyCombo? combo)
    {
        _combo = combo;
        StatusText.Text = "";
        UpdateText();
    }

    public void ShowRegistration(bool live)
    {
        if (!live && !_recording)
            StatusText.Text = "macOS or another app already uses this shortcut, so it doesn't work right now. Pick different keys.";
        else if (live && StatusText.Text?.StartsWith("macOS or another app", StringComparison.Ordinal) == true)
            StatusText.Text = "";
    }

    private void StartRecording()
    {
        if (_recording)
            return;
        _recording = true;
        StatusText.Text = "";
        UpdateText();
        RecordingStarted?.Invoke();
    }

    private void StopRecording()
    {
        if (!_recording)
            return;
        _recording = false;
        UpdateText();
        RecordingEnded?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!_recording)
        {
            base.OnKeyDown(e);
            return;
        }

        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            StopRecording();
            return;
        }

        if (e.Key is Key.Back or Key.Delete)
        {
            _combo = null;
            StopRecording();
            ComboChanged?.Invoke(null);
            return;
        }

        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return; // wait for the real key

        var code = MacKeyCodes.FromPhysicalKey(e.PhysicalKey);
        if (code is null)
        {
            StatusText.Text = "OddSnap can't use that key for a shortcut.";
            return;
        }

        var modifiers = HotkeyModifiers.None;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) modifiers |= HotkeyModifiers.Control;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) modifiers |= HotkeyModifiers.Option;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) modifiers |= HotkeyModifiers.Shift;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Meta)) modifiers |= HotkeyModifiers.Command;
        var combo = new HotkeyCombo(code.Value, modifiers);

        var refusal = _refusal(combo);
        if (refusal is not null)
        {
            StatusText.Text = refusal;
            return;
        }

        _combo = combo;
        StopRecording();
        ComboChanged?.Invoke(combo);
    }

    private void UpdateText()
    {
        Content = _recording ? "Type the shortcut…" : _combo?.Display ?? "None";
        FontWeight = _recording ? FontWeight.Normal : FontWeight.SemiBold;
    }
}
