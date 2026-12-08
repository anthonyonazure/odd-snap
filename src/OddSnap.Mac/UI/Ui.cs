using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace OddSnap.Mac.UI;

/// <summary>
/// The parts every OddSnap window is built from, so all of them look like one Mac app: grouped
/// rounded sections with the label on the left and the control on the right (System Settings),
/// secondary text in the system grey, alerts with the app icon, and Command W to close.
/// </summary>
internal static class Ui
{
    /// <summary>Padding inside a window or a page.</summary>
    public const double WindowPadding = 20;

    public static Button Button(string text, Action onClick, bool primary = false, string? tip = null)
    {
        var button = new Button
        {
            Content = L.T(text),
            MinWidth = 64,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        if (primary)
            button.Classes.Add("accent");
        if (tip is not null)
            ToolTip.SetTip(button, L.T(tip));
        Avalonia.Automation.AutomationProperties.SetName(button, L.T(tip ?? text));
        button.Click += (_, _) => onClick();
        return button;
    }

    public static TextBlock Title(string text) => new()
    {
        Text = L.T(text),
        FontSize = 13,
        FontWeight = FontWeight.Bold,
        TextWrapping = TextWrapping.Wrap,
    };

    public static TextBlock Text(string text) => new() { Text = L.T(text), TextWrapping = TextWrapping.Wrap };

    public static TextBlock Caption(string text)
    {
        var block = new TextBlock { Text = L.T(text) };
        block.Classes.Add("caption");
        return block;
    }

    public static TextBlock Section(string text)
    {
        var block = new TextBlock { Text = L.T(text) };
        block.Classes.Add("section");
        return block;
    }

    public static TextBlock PageTitle(string text)
    {
        var block = new TextBlock { Text = L.T(text) };
        block.Classes.Add("pagetitle");
        return block;
    }

    public static StackPanel Row(params Control[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.AddRange(children);
        return panel;
    }

    public static StackPanel Column(double spacing, params Control[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Vertical, Spacing = spacing };
        panel.Children.AddRange(children);
        return panel;
    }

    /// <summary>Binds a property to a theme colour, so it follows light and dark live.</summary>
    public static T Themed<T>(T control, AvaloniaProperty property, string key) where T : Control
    {
        control.Bind(property, control.GetResourceObservable(key));
        return control;
    }

    /// <summary>A rounded group of rows with thin separators between them, as in System Settings.</summary>
    public static Control Group(string? title, string? footer, params Control?[] rows) => Group(title, footer, (IEnumerable<Control?>)rows);

    public static Control Group(string? title, string? footer, IEnumerable<Control?> rows)
    {
        var list = new StackPanel();
        var first = true;
        foreach (var row in rows)
        {
            if (row is null)
                continue;
            if (!first)
                list.Children.Add(Separator(row));
            list.Children.Add(row);
            first = false;
        }

        var box = Themed(new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(0.5),
            Child = list,
            ClipToBounds = true,
        }, Border.BackgroundProperty, "OsGroupBrush");
        Themed(box, Border.BorderBrushProperty, "OsGroupBorderBrush");

        var group = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
        if (!string.IsNullOrWhiteSpace(title))
        {
            var header = new TextBlock { Text = L.T(title) };
            header.Classes.Add("groupheader");
            group.Children.Add(header);
        }

        group.Children.Add(box);
        if (!string.IsNullOrWhiteSpace(footer))
        {
            var note = Caption(footer);
            note.Margin = new Thickness(10, 6, 10, 0);
            group.Children.Add(note);
        }

        return group;
    }

    /// <summary>A thin line between rows; it follows a row's visibility so hidden rows leave no double line.</summary>
    private static Control Separator(Control row)
    {
        var line = Themed(new Border { Height = 0.5, Margin = new Thickness(12, 0, 0, 0) }, Border.BackgroundProperty, "OsSeparatorBrush");
        line.Bind(Visual.IsVisibleProperty, row.GetObservable(Visual.IsVisibleProperty));
        return line;
    }

    /// <summary>
    /// A setting: the label (and an optional explanation) on the left, wrapping as needed, and the
    /// control on the right, never wider than a third of the row.
    /// </summary>
    public static Control SettingRow(string label, string? caption, Control? accessory) =>
        LiveSettingRow(label, string.IsNullOrWhiteSpace(caption) ? null : Caption(caption), accessory);

    /// <summary>A setting row whose explanation is a live text (a status that changes).</summary>
    public static Control LiveSettingRow(string label, TextBlock? caption, Control? accessory)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = L.T(label), TextWrapping = TextWrapping.Wrap });
        if (caption is not null)
            text.Children.Add(caption);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(12, 8),
            MinHeight = 24,
        };
        grid.Children.Add(text);
        if (accessory is not null)
        {
            accessory.VerticalAlignment = VerticalAlignment.Center;
            accessory.HorizontalAlignment = HorizontalAlignment.Right;
            accessory.Margin = new Thickness(16, 0, 0, 0);
            Grid.SetColumn(accessory, 1);
            grid.Children.Add(accessory);
        }

        return grid;
    }

    /// <summary>A setting whose control needs the full width (a text field, a folder): label above, control below.</summary>
    public static Control StackedRow(string label, string? caption, Control control)
    {
        var panel = new StackPanel { Spacing = 5, Margin = new Thickness(12, 9) };
        panel.Children.Add(new TextBlock { Text = L.T(label), TextWrapping = TextWrapping.Wrap });
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        panel.Children.Add(control);
        if (!string.IsNullOrWhiteSpace(caption))
            panel.Children.Add(Caption(caption));
        return panel;
    }

    /// <summary>A row of text only (a status line inside a group).</summary>
    public static Control NoteRow(TextBlock text)
    {
        text.Margin = new Thickness(12, 9);
        return text;
    }

    /// <summary>A Mac-style switch.</summary>
    public static ToggleSwitch Switch(bool value, Action<bool> onChange, string name)
    {
        var toggle = new ToggleSwitch { IsChecked = value };
        Avalonia.Automation.AutomationProperties.SetName(toggle, L.T(name));
        toggle.IsCheckedChanged += (_, _) => onChange(toggle.IsChecked == true);
        return toggle;
    }

    /// <summary>A pop-up button whose long items truncate instead of spilling out.</summary>
    public static MacComboBox Popup(IReadOnlyList<string> items, int selected, Action<int> onChange, double width = 200, string? name = null)
    {
        var combo = new MacComboBox
        {
            ItemsSource = items,
            SelectedIndex = Math.Max(0, selected),
            Width = width,
            ItemTemplate = new FuncDataTemplate<string>((s, _) => new TextBlock { Text = s, TextTrimming = TextTrimming.CharacterEllipsis }),
        };
        if (name is not null)
            Avalonia.Automation.AutomationProperties.SetName(combo, L.T(name));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0)
                onChange(combo.SelectedIndex);
        };
        return combo;
    }

    public static WindowIcon AppIcon()
    {
        using var stream = AssetLoader.Open(new Uri("avares://OddSnap/Assets/oddsnap.png"));
        return new WindowIcon(stream);
    }

    public static Bitmap AppIconBitmap()
    {
        using var stream = AssetLoader.Open(new Uri("avares://OddSnap/Assets/oddsnap.png"));
        return new Bitmap(stream);
    }

    public static Bitmap LoadBitmap(byte[] png, int? decodeWidth = null)
    {
        using var stream = new MemoryStream(png);
        return decodeWidth is { } width ? Bitmap.DecodeToWidth(stream, width) : new Bitmap(stream);
    }

    /// <summary>A plain window with OddSnap's standard chrome.</summary>
    public static Window Window(string title, double width, double height)
    {
        var window = new Window
        {
            Title = title,
            Width = width,
            Height = height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Icon = AppIcon(),
        };
        CloseOnCommandW(window);
        return window;
    }

    public static Border Card(Control child) => Themed(new Border
    {
        Child = child,
        Padding = new Thickness(14),
        CornerRadius = new CornerRadius(10),
        BorderThickness = new Thickness(0.5),
    }, Border.BackgroundProperty, "OsGroupBrush");

    /// <summary>Command W closes the window, as everywhere on the Mac.</summary>
    public static void CloseOnCommandW(Window window)
    {
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.W && e.KeyModifiers.HasFlag(KeyModifiers.Meta))
            {
                e.Handled = true;
                window.Close();
            }
        };
    }

    /// <summary>
    /// A Mac alert: the app icon on the left, a bold title, the message, and the buttons on the
    /// right with the main one last. Return presses the main button and Esc the first.
    /// </summary>
    public static Control Alert(string title, string message, IReadOnlyList<Button> buttons, Control? extra = null, int cancelIndex = 0)
    {
        var icon = new Image { Source = AppIconBitmap(), Width = 56, Height = 56, VerticalAlignment = VerticalAlignment.Top };
        var text = new StackPanel { Spacing = 8 };
        text.Children.Add(Title(title));
        if (!string.IsNullOrWhiteSpace(message))
            text.Children.Add(new TextBlock { Text = L.T(message), TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        if (extra is not null)
            text.Children.Add(extra);

        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), ItemSpacing = 8, LineSpacing = 8 };
        for (var i = 0; i < buttons.Count; i++)
        {
            var button = buttons[i];
            button.MinWidth = 76;
            if (i == buttons.Count - 1)
                button.IsDefault = true;
            if (i == cancelIndex && buttons.Count > 1)
                button.IsCancel = true;
            row.Children.Add(button);
        }

        text.Children.Add(row);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(WindowPadding) };
        grid.Children.Add(icon);
        text.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }

    /// <summary>A system symbol (drawn by macOS at start) tinted with a theme colour, or white.</summary>
    public static Control Symbol(string? path, double size, string brushKey = "OsTextBrush", IBrush? fixedBrush = null)
    {
        if (path is not null)
        {
            try
            {
                var shape = new Border
                {
                    Width = size,
                    Height = size,
                    OpacityMask = new ImageBrush(new Bitmap(path)) { Stretch = Stretch.Uniform },
                };
                if (fixedBrush is not null)
                    shape.Background = fixedBrush;
                else
                    Themed(shape, Border.BackgroundProperty, brushKey);
                return shape;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException)
            {
                OddSnap.Mac.MacLog.Warn("ui", $"Symbol {Path.GetFileName(path)} could not be read: {ex.Message}");
            }
        }

        return new Border { Width = size, Height = size };
    }

    /// <summary>A System Settings sidebar icon: a white symbol on a coloured rounded square.</summary>
    public static Control SidebarIcon(string? symbolPath, Color color) => new Border
    {
        Width = 22,
        Height = 22,
        CornerRadius = new CornerRadius(6),
        Background = new SolidColorBrush(color),
        Child = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = Symbol(symbolPath, 14, fixedBrush: Brushes.White),
        },
    };
}
