using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OddSnap.Services;
using OddSnap.Services.Destinations;
using OddSnap.Services.Destinations.OAuth;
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
/// Adds or edits one cloud destination on Windows: its name, the kind's own settings (built from
/// the shared catalog), the folder, the file naming pattern, the link on the clipboard and whether
/// every capture goes there. Sign in opens the service's page in the default browser; Test writes
/// a small file, checks the link and removes it. Secrets go straight to the Credential Manager and
/// are never shown again.
/// </summary>
public sealed class CloudDestinationEditorWindow : Window
{
    private readonly DestinationConnection _draft;
    private readonly bool _isNew;
    private readonly DestinationInfo _info;
    private readonly StackPanel _body = new() { Margin = new Thickness(20, 16, 20, 8) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Dictionary<string, Func<string>> _secretInputs = [];
    private CancellationTokenSource? _working;
    private bool _wroteSecrets;
    private bool _saved;

    public CloudDestinationEditorWindow(DestinationConnection connection, bool isNew)
    {
        _draft = connection.Clone();
        _isNew = isNew;
        _info = DestinationCatalog.Info(connection.Kind);
        Title = isNew ? $"Add {_info.Name}" : _draft.DisplayName;
        Width = 600;
        Height = 680;
        MinWidth = 480;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResize;

        var cancel = FooterButton("Cancel", Close);
        var save = FooterButton("Save", Save);
        save.IsDefault = true;
        var footer = new DockPanel { Margin = new Thickness(20, 8, 20, 16), LastChildFill = false };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(cancel);
        right.Children.Add(save);
        DockPanel.SetDock(right, Dock.Right);
        footer.Children.Add(right);
        if (!isNew)
        {
            var remove = FooterButton("Remove…", ConfirmRemove);
            DockPanel.SetDock(remove, Dock.Left);
            footer.Children.Add(remove);
        }

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        ApplyTheme();
        Theme.Changed += ApplyTheme;
        SourceInitialized += (_, _) => OddSnapWindowChrome.Apply(this);
        Closed += (_, _) =>
        {
            Theme.Changed -= ApplyTheme;
            _working?.Cancel();
            if (_isNew && !_saved && _wroteSecrets)
                DestinationSecretKeys.Forget(App.CloudUploader.Secrets, _draft);
        };
        Build();
    }

    private void ApplyTheme()
    {
        Background = Theme.Brush(Theme.BgPrimary);
        Foreground = Theme.Brush(Theme.TextPrimary);
        _status.Foreground = Theme.Brush(Theme.TextSecondary);
    }

    private static Button FooterButton(string text, Action run)
    {
        var button = new Button { Content = LocalizationService.Translate(text), MinWidth = 90, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(6, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        button.Click += (_, _) => run();
        return button;
    }

    private TextBlock Caption(string text) => new()
    {
        Text = LocalizationService.Translate(text),
        TextWrapping = TextWrapping.Wrap,
        FontSize = 11.5,
        Opacity = 0.75,
        Margin = new Thickness(0, 2, 0, 0),
    };

    private TextBlock Heading(string text) => new() { Text = LocalizationService.Translate(text), FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0, 14, 0, 6) };

    /// <summary>A label (with help under it) and its control on one line.</summary>
    private FrameworkElement Row(string label, string? help, FrameworkElement control)
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        text.Children.Add(new TextBlock { Text = LocalizationService.Translate(label), TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(help))
            text.Children.Add(Caption(help));
        grid.Children.Add(text);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        System.Windows.Automation.AutomationProperties.SetName(control, label);
        return grid;
    }

    private TextBox Box(string value, string? placeholder, Action<string> changed)
    {
        var box = new TextBox { Text = value, Width = 260, ToolTip = placeholder };
        box.TextChanged += (_, _) => changed(box.Text.Trim());
        return box;
    }

    private void Build()
    {
        _body.Children.Clear();
        _secretInputs.Clear();
        _body.Children.Add(Caption(_info.FullDescription));
        _body.Children.Add(Row("Name", "How it is listed on the preview and in Settings.", Box(_draft.Name, null, v => _draft.Name = v)));
        foreach (var field in _info.Fields.Where(f => !f.Advanced && f.AppliesTo(_draft)))
            _body.Children.Add(FieldRow(field));

        if (_info.SignsInWithBrowser)
        {
            _body.Children.Add(Heading("Account"));
            _body.Children.Add(SignInRow());
        }

        _body.Children.Add(Heading("Uploads"));
        var example = Caption("");
        void ShowExample() => example.Text = string.Format(LocalizationService.Translate("For example: {0}"),
            DestinationNaming.RemotePath(_draft, @"C:\OddSnap\2026-12-14-09-30-12-a3f1.png", new DestinationCaptureInfo(1920, 1080, "msedge")));
        _body.Children.Add(Row(_info.FolderLabel, "A / makes subfolders. Made if missing.", Box(_draft.Folder, "OddSnap", v =>
        {
            _draft.Folder = v.Trim('\\');
            ShowExample();
        })));
        var pattern = Box(_draft.NamingPattern, "Blank keeps the capture's name", v =>
        {
            _draft.NamingPattern = v;
            ShowExample();
        });
        var patternRow = (Grid)Row("File name pattern", "Tokens: {name} {year} {month} {day} {hour} {min} {sec} {rand} {w} {h} {process}.", pattern);
        ((StackPanel)patternRow.Children[0]).Children.Add(example);
        _body.Children.Add(patternRow);
        ShowExample();

        var modes = _info.LinkModes.ToList();
        var link = new ComboBox { Width = 200 };
        foreach (var mode in modes)
            link.Items.Add(mode switch { DestinationLinkMode.Shareable => "Shareable link", DestinationLinkMode.Private => "Private link", _ => "No link" });
        link.SelectedIndex = Math.Max(0, modes.IndexOf(_draft.LinkMode));
        var linkNote = Caption("");
        void ShowLinkNote() => linkNote.Text = _draft.LinkMode switch
        {
            DestinationLinkMode.Shareable => _info.ShareableNote,
            DestinationLinkMode.Private => "A link that opens only for you (or people already allowed in).",
            _ => "Uploads without touching the clipboard.",
        };
        link.SelectionChanged += (_, _) =>
        {
            if (link.SelectedIndex >= 0)
                _draft.LinkMode = modes[link.SelectedIndex];
            ShowLinkNote();
        };
        ShowLinkNote();
        var linkRow = (Grid)Row("Link on the clipboard", null, link);
        ((StackPanel)linkRow.Children[0]).Children.Add(linkNote);
        _body.Children.Add(linkRow);

        if (_draft.Kind is DestinationKind.S3 or DestinationKind.GoogleCloudStorage or DestinationKind.AzureBlob)
        {
            var days = Box(_draft.LinkDays.ToString(System.Globalization.CultureInfo.InvariantCulture), null, v =>
            {
                if (int.TryParse(v, out var d))
                    _draft.LinkDays = Math.Clamp(d, 1, 365);
            });
            days.Width = 80;
            _body.Children.Add(Row("Shareable link lasts (days)", _draft.Kind == DestinationKind.AzureBlob ? null : "Amazon S3 and Google allow at most 7.", days));
        }

        var automatic = new CheckBox { IsChecked = _draft.Automatic };
        automatic.Checked += (_, _) => _draft.Automatic = true;
        automatic.Unchecked += (_, _) => _draft.Automatic = false;
        _body.Children.Add(Row("Send every capture here", "Screenshots, scrolling captures, recordings and GIFs upload on their own.", automatic));

        var advanced = _info.Fields.Where(f => f.Advanced && f.AppliesTo(_draft)).ToList();
        if (advanced.Count > 0)
        {
            var panel = new StackPanel();
            foreach (var field in advanced)
                panel.Children.Add(FieldRow(field));
            _body.Children.Add(new Expander { Header = LocalizationService.Translate("Advanced"), Content = panel, Margin = new Thickness(0, 12, 0, 0) });
        }

        _body.Children.Add(Heading("Check"));
        var test = new Button { Content = LocalizationService.Translate("Test"), MinWidth = 90, Padding = new Thickness(12, 5, 12, 5), HorizontalAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetName(test, "Test this destination");
        test.Click += async (_, _) => await TestAsync();
        _body.Children.Add(test);
        _body.Children.Add(_status);
        _body.Children.Add(Caption("Passwords, keys and sign-ins are kept in Windows Credential Manager, never in the settings file."));
    }

    private FrameworkElement FieldRow(DestinationField field)
    {
        var label = field.Label + (field.Required || field.Kind is DestinationFieldKind.Toggle or DestinationFieldKind.Choice ? "" : " (optional)");
        switch (field.Kind)
        {
            case DestinationFieldKind.Secret:
            case DestinationFieldKind.LongSecret:
                return SecretRow(field, label);
            case DestinationFieldKind.Toggle:
                var on = (_draft.Get(field.Key) is { Length: > 0 } v ? v : field.Default ?? "false").Equals("true", StringComparison.OrdinalIgnoreCase);
                var check = new CheckBox { IsChecked = on };
                check.Checked += (_, _) => _draft.Set(field.Key, "true");
                check.Unchecked += (_, _) => _draft.Set(field.Key, "false");
                return Row(label, field.Help, check);
            case DestinationFieldKind.Choice:
                var choices = field.Choices.ToList();
                var current = _draft.Get(field.Key) is { Length: > 0 } c ? c : field.Default ?? choices[0].Value;
                var combo = new ComboBox { Width = 260 };
                foreach (var choice in choices)
                    combo.Items.Add(choice.Label);
                combo.SelectedIndex = Math.Max(0, choices.FindIndex(x => x.Value == current));
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedIndex < 0 || choices[combo.SelectedIndex].Value == current)
                        return;
                    StoreTypedSecrets();
                    _draft.Set(field.Key, choices[combo.SelectedIndex].Value);
                    Dispatcher.BeginInvoke(Build);
                };
                return Row(label, field.Help, combo);
            default:
                return Row(label, field.Help, Box(_draft.Get(field.Key) is { Length: > 0 } t ? t : field.Default ?? "", field.Placeholder, value => _draft.Set(field.Key, value)));
        }
    }

    private FrameworkElement SecretRow(DestinationField field, string label)
    {
        var key = DestinationSecretKeys.For(_draft.Id, field.Key);
        bool Saved() => !string.IsNullOrEmpty(App.CloudUploader.Secrets.Get(key));
        var state = Caption(Saved() ? "Saved in Credential Manager. Type to replace." : field.Placeholder ?? "Not set");
        FrameworkElement input;
        if (field.Kind == DestinationFieldKind.LongSecret)
        {
            var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80, Width = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            _secretInputs[field.Key] = () =>
            {
                var value = box.Text.Trim();
                box.Text = "";
                return value;
            };
            input = box;
        }
        else
        {
            var box = new PasswordBox { Width = 260 };
            _secretInputs[field.Key] = () =>
            {
                var value = box.Password.Trim();
                box.Password = "";
                return value;
            };
            input = box;
        }

        var remove = new Button { Content = LocalizationService.Translate("Remove"), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Right, Visibility = Saved() ? Visibility.Visible : Visibility.Collapsed };
        remove.Click += (_, _) =>
        {
            App.CloudUploader.Secrets.Set(key, null);
            state.Text = LocalizationService.Translate("Not set");
            remove.Visibility = Visibility.Collapsed;
        };
        var stack = new StackPanel();
        stack.Children.Add(input);
        stack.Children.Add(remove);
        var row = (Grid)Row(label, field.Help, stack);
        ((StackPanel)row.Children[0]).Children.Add(state);
        return row;
    }

    private bool StoreTypedSecrets()
    {
        var ok = true;
        foreach (var (field, take) in _secretInputs)
        {
            var value = take();
            if (value.Length == 0)
                continue;
            ok &= App.CloudUploader.Secrets.Set(DestinationSecretKeys.For(_draft.Id, field), value);
            _wroteSecrets = true;
        }

        if (!ok)
            _status.Text = LocalizationService.Translate("Windows Credential Manager refused to save. Nothing secret was written anywhere else.");
        return ok;
    }

    private FrameworkElement SignInRow()
    {
        var caption = Caption("");
        var button = new Button { MinWidth = 100, Padding = new Thickness(12, 5, 12, 5) };
        void Show()
        {
            var signedIn = App.CloudUploader.Tokens.IsSignedIn(_draft);
            caption.Text = signedIn
                ? $"Signed in as {_draft.Account ?? "an account"}."
                : $"Sign in with {OAuthProviders.For(_draft.Kind)!.Service} in your browser.";
            button.Content = LocalizationService.Translate(signedIn ? "Sign out" : "Sign in…");
        }

        button.Click += async (_, _) =>
        {
            if (_working is not null)
            {
                _working.Cancel();
                return;
            }

            if (App.CloudUploader.Tokens.IsSignedIn(_draft))
            {
                App.CloudUploader.Tokens.SignOut(_draft);
                _draft.Account = null;
                Show();
                return;
            }

            if (!StoreTypedSecrets())
                return;
            _wroteSecrets = true;
            _working = new CancellationTokenSource();
            caption.Text = LocalizationService.Translate("Finish signing in in your browser. Click Cancel to stop.");
            button.Content = LocalizationService.Translate("Cancel");
            string? problem = null;
            try
            {
                await App.CloudUploader.Tokens.SignInAsync(_draft, OpenBrowser, _working.Token);
                _draft.Account = await App.CloudUploader.DescribeAsync(_draft, _working.Token) ?? _draft.Account;
                AppDiagnostics.LogInfo("destinations.signin", $"Signed in {_draft.Kind} connection {_draft.Id}.");
            }
            catch (DestinationException ex)
            {
                problem = ex.Message;
                AppDiagnostics.LogWarning("destinations.signin", $"Sign-in for {_draft.Kind} {_draft.Id} did not finish: {ex.Message}");
            }

            _working.Dispose();
            _working = null;
            Show();
            if (problem is not null)
                caption.Text = problem;
        };
        Show();
        var row = (Grid)Row("Account", null, button);
        ((StackPanel)row.Children[0]).Children.Add(caption);
        return row;
    }

    internal static void OpenBrowser(string url)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogWarning("destinations.browser", ex.Message);
        }
    }

    private async Task TestAsync()
    {
        if (_working is not null || !StoreTypedSecrets())
            return;
        _working = new CancellationTokenSource();
        _status.Text = LocalizationService.Translate("Testing…");
        _status.BringIntoView();
        var draft = _draft.Clone();
        var result = await Task.Run(() => App.CloudUploader.TestAsync(draft, _working.Token));
        _working.Dispose();
        _working = null;
        if (result.Success)
        {
            _status.Text = "✓ " + result.Note;
            _status.BringIntoView();
            return;
        }

        _status.Text = result.Error ?? "The test failed.";
        _status.BringIntoView();
        if (result.HostFingerprint is { } fingerprint && _draft.Kind == DestinationKind.Sftp &&
            ThemedConfirmDialog.Confirm(this, "Trust this server?", result.Error ?? fingerprint, "Trust", "Don't trust", danger: false))
        {
            _draft.Set("hostKey", fingerprint);
            Build();
            _status.Text = $"Trusted {fingerprint}. Test again to check the sign-in.";
        }
    }

    private void Save()
    {
        if (!StoreTypedSecrets())
            return;
        if (string.IsNullOrWhiteSpace(_draft.Name))
            _draft.Name = _info.Name;
        var list = App.CloudConnections.ToList();
        var index = list.FindIndex(c => c.Id == _draft.Id);
        if (index >= 0)
            list[index] = _draft.Clone();
        else
            list.Add(_draft.Clone());
        App.SaveCloudConnections(list);
        _saved = true;
        AppDiagnostics.LogInfo("destinations.save", $"Saved {DestinationUploader.Describe(_draft)}.");
        Close();
    }

    private void ConfirmRemove()
    {
        if (!ThemedConfirmDialog.Confirm(this, $"Remove {_draft.DisplayName}?",
                "OddSnap forgets this destination and its sign-in or keys. Files already uploaded stay where they are.", "Remove", "Cancel"))
            return;
        App.RemoveCloudConnection(_draft);
        _saved = true;
        Close();
    }
}
