using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace OddSnap.Mac.UI;

/// <summary>
/// Small factories so every window is built from the same parts: OddSnap's restraint rules
/// (monochrome, subtle borders, no decoration) carried over from the Windows design system.
/// </summary>
internal static class Ui
{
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
        FontSize = 15,
        FontWeight = FontWeight.SemiBold,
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

    public static WindowIcon AppIcon()
    {
        using var stream = AssetLoader.Open(new Uri("avares://OddSnap/Assets/oddsnap.png"));
        return new WindowIcon(stream);
    }

    public static Bitmap LoadBitmap(byte[] png, int? decodeWidth = null)
    {
        using var stream = new MemoryStream(png);
        return decodeWidth is { } width ? Bitmap.DecodeToWidth(stream, width) : new Bitmap(stream);
    }

    /// <summary>A plain window with OddSnap's standard chrome.</summary>
    public static Window Window(string title, double width, double height)
    {
        return new Window
        {
            Title = title,
            Width = width,
            Height = height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Icon = AppIcon(),
        };
    }

    public static Border Card(Control child) => new()
    {
        Child = child,
        Padding = new Thickness(14),
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        BorderBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
    };
}
