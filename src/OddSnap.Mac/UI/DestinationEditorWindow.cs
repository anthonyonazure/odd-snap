using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OddSnap.Mac.Services;
using OddSnap.Services.Destinations;

namespace OddSnap.Mac.UI;

/// <summary>
/// Adds or edits one cloud destination: its name, the kind's own settings (built from the shared
/// catalog), the folder, the file naming pattern, which link goes on the clipboard and whether
/// every capture goes there. Sign In opens the service's page in the browser; Test writes a small
/// file, checks the link and removes the file. Secrets are typed into password boxes that never
/// show a saved value, and go straight to the Keychain.
/// </summary>
internal sealed class DestinationEditorWindow : Window
{
    private readonly AppController _controller;
    private readonly DestinationConnection _draft;
    private readonly bool _isNew;
    private readonly DestinationInfo _info;
    private readonly TextBlock _status = Ui.Caption("");
    private readonly StackPanel _body = new() { Margin = new Thickness(22, 18, 22, 8) };
    private readonly Dictionary<string, TextBox> _secretBoxes = [];
    private CancellationTokenSource? _working;
    private bool _wroteSecrets;
    private bool _saved;

    public DestinationEditorWindow(AppController controller, DestinationConnection connection, bool isNew)
    {
        _controller = controller;
        _draft = connection.Clone();
        _isNew = isNew;
        _info = DestinationCatalog.Info(connection.Kind);
        Title = isNew ? string.Format(L.T("Add {0}"), _info.Name) : _draft.DisplayName;
        Icon = Ui.AppIcon();
        Width = 560;
        Height = 640;
        MinWidth = 480;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.CloseOnCommandW(this);

        var cancel = Ui.Button(L.T("Cancel"), Close);
        var save = Ui.Button(L.T("Save"), Save, primary: true);
        var footer = new DockPanel { Margin = new Thickness(22, 8, 22, 16), LastChildFill = false };
        var right = Ui.Row(cancel, save);
        DockPanel.SetDock(right, Dock.Right);
        footer.Children.Add(right);
        if (!isNew)
        {
            var remove = Ui.Button(L.T("Remove…"), ConfirmRemove);
            DockPanel.SetDock(remove, Dock.Left);
            footer.Children.Add(remove);
        }

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = _body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        Content = root;
        Build();
        Closed += (_, _) =>
        {
            _working?.Cancel();
            // A new connection that was signed in or tested but never saved leaves nothing behind.
            if (_isNew && !_saved && _wroteSecrets)
                DestinationSecretKeys.Forget(_controller.Destinations.Secrets, _draft);
        };
    }

    private void Build()
    {
        _body.Children.Clear();
        _secretBoxes.Clear();
        _body.Children.Add(Ui.Caption(_info.FullDescription));
        _body.Children[^1].Margin = new Thickness(2, 0, 2, 14);

        var name = new TextBox { Text = _draft.Name, Width = 240 };
        Avalonia.Automation.AutomationProperties.SetName(name, "Name");
        name.TextChanged += (_, _) => _draft.Name = (name.Text ?? "").Trim();
        var rows = new List<Control?> { Ui.SettingRow("Name", "How it is listed on the card and in Settings.", name) };
        rows.AddRange(_info.Fields.Where(f => !f.Advanced && f.AppliesTo(_draft)).Select(FieldRow));
        _body.Children.Add(Ui.Group(null, null, rows));

        if (_info.SignsInWithBrowser)
            _body.Children.Add(Ui.Group(L.T("Account"), null, SignInRow()));

        var folder = new TextBox { Text = _draft.Folder, Width = 240, Watermark = "OddSnap" };
        Avalonia.Automation.AutomationProperties.SetName(folder, _info.FolderLabel);
        folder.TextChanged += (_, _) => _draft.Folder = (folder.Text ?? "").Trim().Trim('\\');

        var example = Ui.Caption("");
        void ShowExample() => example.Text = string.Format(L.T("For example: {0}"),
            DestinationNaming.RemotePath(_draft, "/tmp/oddsnap_2026-12-14_09-30-12_a3f1.png", new DestinationCaptureInfo(1920, 1080, "Safari")));
        var pattern = new TextBox { Text = _draft.NamingPattern, Width = 240, Watermark = L.T("Keep the capture's name") };
        Avalonia.Automation.AutomationProperties.SetName(pattern, "File name pattern");
        pattern.TextChanged += (_, _) =>
        {
            _draft.NamingPattern = (pattern.Text ?? "").Trim();
            ShowExample();
        };
        folder.TextChanged += (_, _) => ShowExample();
        ShowExample();

        var modes = _info.LinkModes.ToList();
        var modeNames = modes.Select(m => m switch
        {
            DestinationLinkMode.Shareable => L.T("Shareable link"),
            DestinationLinkMode.Private => L.T("Private link"),
            _ => L.T("No link"),
        }).ToList();
        var linkNote = Ui.Caption("");
        void ShowLinkNote() => linkNote.Text = _draft.LinkMode switch
        {
            DestinationLinkMode.Shareable => _info.ShareableNote,
            DestinationLinkMode.Private => L.T("A link that opens only for you (or people already allowed in)."),
            _ => L.T("Uploads without touching the clipboard."),
        };
        ShowLinkNote();
        var link = Ui.Popup(modeNames, Math.Max(0, modes.IndexOf(_draft.LinkMode)), i =>
        {
            _draft.LinkMode = modes[i];
            ShowLinkNote();
        }, 170, "Link on the clipboard");

        var placement = new List<Control?>
        {
            Ui.SettingRow(_info.FolderLabel, L.T("A / makes subfolders. Made if missing."), folder),
            Ui.LiveSettingRow(L.T("File name pattern"), example, pattern),
            Ui.LiveSettingRow(L.T("Link on the clipboard"), linkNote, link),
        };
        if (_draft.Kind is DestinationKind.S3 or DestinationKind.GoogleCloudStorage or DestinationKind.AzureBlob)
        {
            var days = new NumericUpDown { Minimum = 1, Maximum = _draft.Kind == DestinationKind.AzureBlob ? 365 : 7, Value = Math.Clamp(_draft.LinkDays, 1, 365), FormatString = "0", Width = 110 };
            Avalonia.Automation.AutomationProperties.SetName(days, "Shareable link lasts (days)");
            days.ValueChanged += (_, _) => _draft.LinkDays = (int)(days.Value ?? 7);
            placement.Add(Ui.SettingRow(L.T("Shareable link lasts (days)"), _draft.Kind == DestinationKind.AzureBlob ? null : L.T("Amazon S3 and Google allow at most 7."), days));
        }

        placement.Add(Ui.SettingRow(L.T("Send every capture here"), L.T("Screenshots, scrolling captures, recordings and GIFs upload on their own."),
            Ui.Switch(_draft.Automatic, v => _draft.Automatic = v, "Send every capture here")));
        _body.Children.Add(Ui.Group(L.T("Uploads"), L.T("Pattern tokens: {name} {year} {month} {day} {hour} {min} {sec} {rand} {w} {h} {process}."), placement));

        var advanced = _info.Fields.Where(f => f.Advanced && f.AppliesTo(_draft)).ToList();
        if (advanced.Count > 0)
        {
            var expander = new Expander { Header = L.T("Advanced"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 18), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
            expander.Content = Ui.Group(null, null, advanced.Select(FieldRow));
            _body.Children.Add(expander);
        }

        var test = Ui.Button(L.T("Test"), () => _ = TestAsync(), tip: "Write a small file, check the link, then remove the file");
        Avalonia.Automation.AutomationProperties.SetName(test, L.T("Test this destination"));
        _status.TextWrapping = TextWrapping.Wrap;
        _body.Children.Add(Ui.Group(L.T("Check"), L.T("Passwords, keys and sign-ins are kept in your macOS Keychain, never in the settings file."),
            Ui.LiveSettingRow(L.T("Test this destination"), _status, test)));
    }

    private Control FieldRow(DestinationField field)
    {
        Control editor;
        var label = L.T(field.Label);
        switch (field.Kind)
        {
            case DestinationFieldKind.Secret or DestinationFieldKind.LongSecret:
                editor = SecretEditor(field);
                break;
            case DestinationFieldKind.Toggle:
                var on = (_draft.Get(field.Key) is { Length: > 0 } v ? v : field.Default ?? "false").Equals("true", StringComparison.OrdinalIgnoreCase);
                editor = Ui.Switch(on, value => _draft.Set(field.Key, value ? "true" : "false"), field.Label);
                break;
            case DestinationFieldKind.Choice:
                var choices = field.Choices.ToList();
                var current = _draft.Get(field.Key) is { Length: > 0 } c ? c : field.Default ?? choices[0].Value;
                editor = Ui.Popup(choices.Select(x => L.T(x.Label)).ToList(), choices.FindIndex(x => x.Value == current), i =>
                {
                    if (choices[i].Value == current)
                        return;
                    // Redrawing shows the fields the new choice needs; keep anything secret typed so far.
                    StoreTypedSecrets();
                    _draft.Set(field.Key, choices[i].Value);
                    Build();
                }, 220, field.Label);
                break;
            default:
                var box = new TextBox { Text = _draft.Get(field.Key) is { Length: > 0 } text ? text : field.Default ?? "", Width = 240, Watermark = field.Placeholder };
                Avalonia.Automation.AutomationProperties.SetName(box, label);
                box.TextChanged += (_, _) => _draft.Set(field.Key, (box.Text ?? "").Trim());
                editor = box;
                break;
        }

        if (field.Kind == DestinationFieldKind.LongSecret)
            return Ui.StackedRow(label, field.Help, editor);
        return Ui.SettingRow(label + (field.Required ? "" : " " + L.T("(optional)")), field.Help, editor);
    }

    /// <summary>A secret box: never filled with the saved value; typing replaces it, Remove deletes it.</summary>
    private Control SecretEditor(DestinationField field)
    {
        var key = DestinationSecretKeys.For(_draft.Id, field.Key);
        bool Saved() => !string.IsNullOrEmpty(_controller.Destinations.Secrets.Get(key));
        var multiline = field.Kind == DestinationFieldKind.LongSecret;
        var box = new TextBox
        {
            Width = multiline ? double.NaN : 240,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 80 : 24,
            PasswordChar = multiline ? '\0' : '•',
        };
        Avalonia.Automation.AutomationProperties.SetName(box, field.Label);
        var remove = Ui.Button(L.T("Remove"), () => { });
        void Refresh()
        {
            box.Watermark = Saved() ? L.T("Saved in Keychain. Type to replace.") : field.Placeholder ?? L.T("Not set");
            remove.IsVisible = Saved();
        }

        remove.Click += (_, _) =>
        {
            _controller.Destinations.Secrets.Set(key, null);
            Refresh();
        };
        _secretBoxes[field.Key] = box;
        Refresh();
        return multiline ? Ui.Column(4, box, remove) : Ui.Row(box, remove);
    }

    /// <summary>Puts anything typed into secret boxes into the Keychain (before a sign-in, a test or a save).</summary>
    private bool StoreTypedSecrets()
    {
        var ok = true;
        foreach (var (field, box) in _secretBoxes)
        {
            var value = (box.Text ?? "").Trim();
            if (value.Length == 0)
                continue;
            ok &= _controller.Destinations.Secrets.Set(DestinationSecretKeys.For(_draft.Id, field), value);
            _wroteSecrets = true;
            box.Text = "";
            box.Watermark = L.T("Saved in Keychain. Type to replace.");
        }

        if (!ok)
            _status.Text = L.T("macOS refused to save to the Keychain. Nothing secret was written anywhere else.");
        return ok;
    }

    private Control SignInRow()
    {
        var caption = Ui.Caption("");
        var button = Ui.Button("", () => { });
        void Show()
        {
            var signedIn = _controller.Destinations.Tokens.IsSignedIn(_draft);
            caption.Text = signedIn
                ? string.Format(L.T("Signed in as {0}."), _draft.Account ?? L.T("an account"))
                : string.Format(L.T("Sign in with {0} in your browser."), OddSnap.Services.Destinations.OAuth.OAuthProviders.For(_draft.Kind)!.Service);
            button.Content = signedIn ? L.T("Sign Out") : L.T("Sign In…");
            Avalonia.Automation.AutomationProperties.SetName(button, signedIn ? L.T("Sign out") : L.T("Sign in"));
        }

        button.Click += async (_, _) =>
        {
            if (_working is not null)
            {
                _working.Cancel();
                return;
            }

            if (_controller.Destinations.Tokens.IsSignedIn(_draft))
            {
                _controller.Destinations.Tokens.SignOut(_draft);
                _draft.Account = null;
                Show();
                return;
            }

            if (!StoreTypedSecrets())
                return;
            _wroteSecrets = true;
            _working = new CancellationTokenSource();
            caption.Text = L.T("Finish signing in in your browser. Click Cancel to stop.");
            button.Content = L.T("Cancel");
            var problem = await _controller.SignInAsync(_draft, _working.Token);
            _working.Dispose();
            _working = null;
            Show();
            if (problem is not null)
                caption.Text = problem;
        };
        Show();
        return Ui.LiveSettingRow(L.T("Account"), caption, button);
    }

    private async Task TestAsync()
    {
        if (_working is not null || !StoreTypedSecrets())
            return;
        _working = new CancellationTokenSource();
        _status.Text = L.T("Testing…");
        var result = await Task.Run(() => _controller.Destinations.TestAsync(_draft.Clone(), _working.Token));
        _working.Dispose();
        _working = null;
        if (result.Success)
        {
            _status.Text = "✓ " + result.Note;
            return;
        }

        _status.Text = result.Error ?? L.T("The test failed.");
        if (result.HostFingerprint is { } fingerprint && _draft.Kind == DestinationKind.Sftp)
        {
            NoticeWindow.Show(L.T("Trust this server?"), result.Error ?? fingerprint, L.T("Trust"), () =>
            {
                _draft.Set("hostKey", fingerprint);
                Build();
                _status.Text = string.Format(L.T("Trusted {0}. Test again to check the sign-in."), fingerprint);
            }, dismissLabel: L.T("Don't Trust"));
        }
    }

    private void Save()
    {
        if (!StoreTypedSecrets())
            return;
        if (string.IsNullOrWhiteSpace(_draft.Name))
            _draft.Name = _info.Name;
        var list = _controller.Connections.ToList();
        var index = list.FindIndex(c => c.Id == _draft.Id);
        if (index >= 0)
            list[index] = _draft.Clone();
        else
            list.Add(_draft.Clone());
        _controller.SaveConnections(list);
        _saved = true;
        MacLog.Info("destinations", $"Saved {DestinationUploader.Describe(_draft)}.");
        Saved?.Invoke();
        Close();
    }

    private void ConfirmRemove()
    {
        NoticeWindow.Show(string.Format(L.T("Remove {0}?"), _draft.DisplayName),
            L.T("OddSnap forgets this destination and its sign-in or keys. Files already uploaded stay where they are."),
            L.T("Remove"), () =>
            {
                _controller.RemoveConnection(_draft);
                _saved = true;
                Saved?.Invoke();
                Close();
            }, dismissLabel: L.T("Cancel"));
    }

    /// <summary>Raised after Save or Remove, so Settings can redraw its list.</summary>
    public event Action? Saved;
}
