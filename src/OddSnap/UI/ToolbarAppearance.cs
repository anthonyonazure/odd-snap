using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using OddSnap.Models;
using Windows.UI.ViewManagement;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Brushes = System.Windows.Media.Brushes;
using SystemColors = System.Windows.SystemColors;

namespace OddSnap.UI;

/// <summary>Palette scoped to the floating toolbar, never the annotation overlay.</summary>
internal static class ToolbarAppearance
{
    private static readonly UISettings WindowsSettings = new();
    public static event Action? Changed;

    static ToolbarAppearance()
    {
        WindowsSettings.ColorValuesChanged += (_, _) => Changed?.Invoke();
        SystemEvents.UserPreferenceChanged += (_, _) => Changed?.Invoke();
    }

    public static Color WindowsAccent
    {
        get
        {
            var color = WindowsSettings.GetColorValue(UIColorType.Accent);
            return Color.FromRgb(color.R, color.G, color.B);
        }
    }

    public static Color Background(FloatingToolbarSettings settings) => settings.Colour switch
    {
        ToolbarColour.Blue => Parse("#0078D4"),
        ToolbarColour.Green => Parse("#107C41"),
        ToolbarColour.Purple => Parse("#744DA9"),
        ToolbarColour.Light => Parse("#F3F3F3"),
        ToolbarColour.Dark => Parse("#202020"),
        ToolbarColour.Custom => Parse(settings.CustomColour),
        ToolbarColour.Windows => WindowsAccent,
        _ => Theme.BgPrimary,
    };

    private static Color Parse(string value) => (Color)ColorConverter.ConvertFromString(value);
    internal static double Luminance(Color color)
    {
        static double Linear(byte value) => value / 255.0 <= 0.04045
            ? value / 255.0 / 12.92 : Math.Pow((value / 255.0 + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }

    internal static Color Foreground(Color background) => Luminance(background) > 0.179 ? Colors.Black : Colors.White;

    // Shift away from the foreground, retaining at least the base palette's 4.5:1 contrast.
    internal static Color StateBackground(Color background, double amount)
    {
        byte destination = Foreground(background) == Colors.Black ? (byte)255 : (byte)0;
        byte Mix(byte channel) => (byte)Math.Round(channel + (destination - channel) * amount);
        return Color.FromRgb(Mix(background.R), Mix(background.G), Mix(background.B));
    }

    public static void Apply(FrameworkElement scope, FloatingToolbarSettings settings)
        => Apply(scope, settings, SystemParameters.HighContrast);

    internal static void Apply(FrameworkElement scope, FloatingToolbarSettings settings, bool highContrast)
    {
        scope.Resources.Clear();
        scope.Resources["ToolbarButtonBackground"] = Brushes.Transparent;
        scope.Resources["ToolbarTitleBackground"] = Brushes.Transparent;
        scope.Resources["ToolbarInteractionBorder"] = Brushes.Transparent;
        scope.Resources["ToolbarHoverThickness"] = new Thickness(0);
        scope.Resources["ToolbarPressedThickness"] = new Thickness(0);
        if (!highContrast && settings.Colour == ToolbarColour.Default && settings.BackgroundOpacity == 1)
            return; // Preserve the existing theme until the user opts in.

        var background = highContrast ? SystemColors.WindowColor : Background(settings);
        var foreground = highContrast ? SystemColors.WindowTextColor : Foreground(background);
        SolidColorBrush Brush(Color color) => new(color);
        var surface = background;
        surface.A = highContrast ? (byte)255 : (byte)Math.Round(settings.BackgroundOpacity * 255);
        scope.Resources["SolidBackgroundFillColorBaseBrush"] = Brush(surface);
        foreach (var key in new[] { "ToolbarButtonBackground", "ToolbarTitleBackground" })
            scope.Resources[key] = Brush(background);
        foreach (var key in new[] { "TextFillColorPrimaryBrush", "TextFillColorSecondaryBrush", "TextFillColorTertiaryBrush",
                     "AccentFillColorDefaultBrush", "AccentTextFillColorPrimaryBrush", "SystemFillColorCriticalBrush", "SurfaceStrokeColorFlyoutBrush" })
            scope.Resources[key] = Brush(foreground);
        scope.Resources["SubtleFillColorSecondaryBrush"] = Brush(highContrast ? background : StateBackground(background, 0.16));
        scope.Resources["ControlFillColorSecondaryBrush"] = Brush(highContrast ? background : StateBackground(background, 0.28));
        scope.Resources["SubtleFillColorTertiaryBrush"] = Brush(highContrast ? background : StateBackground(background, 0.42));
        scope.Resources["ToolbarDisabledBrush"] = highContrast ? SystemColors.GrayTextBrush : Brush(foreground);
        scope.Resources["ToolbarInteractionBorder"] = Brush(foreground);
        scope.Resources["ToolbarHoverThickness"] = new Thickness(1);
        scope.Resources["ToolbarPressedThickness"] = new Thickness(2);
    }
}
