using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;

namespace OddSnap.UI;

/// <summary>
/// A flat, rounded button for the floating capture toolbar. It never takes keyboard focus, so
/// pressing it leaves the window you were working in active (which "Active window" relies on).
/// </summary>
internal sealed class FloatingToolbarButton : Button
{
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(FloatingToolbarButton), new FrameworkPropertyMetadata(new CornerRadius(8)));

    public static readonly DependencyProperty HoverBackgroundProperty = DependencyProperty.Register(
        nameof(HoverBackground), typeof(System.Windows.Media.Brush), typeof(FloatingToolbarButton), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty PressedBackgroundProperty = DependencyProperty.Register(
        nameof(PressedBackground), typeof(System.Windows.Media.Brush), typeof(FloatingToolbarButton), new FrameworkPropertyMetadata(null));

    private static readonly ControlTemplate SharedTemplate = BuildTemplate();

    public FloatingToolbarButton()
    {
        Template = SharedTemplate;
        Focusable = false;
        IsTabStop = false;
        Padding = new Thickness(0);
        BorderThickness = new Thickness(0);
        HorizontalContentAlignment = System.Windows.HorizontalAlignment.Center;
        VerticalContentAlignment = VerticalAlignment.Center;
        SetResourceReference(BackgroundProperty, "ToolbarButtonBackground");
        SetResourceReference(HoverBackgroundProperty, "SubtleFillColorSecondaryBrush");
        SetResourceReference(PressedBackgroundProperty, "SubtleFillColorTertiaryBrush");
    }

    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public System.Windows.Media.Brush? HoverBackground
    {
        get => (System.Windows.Media.Brush?)GetValue(HoverBackgroundProperty);
        set => SetValue(HoverBackgroundProperty, value);
    }

    public System.Windows.Media.Brush? PressedBackground
    {
        get => (System.Windows.Media.Brush?)GetValue(PressedBackgroundProperty);
        set => SetValue(PressedBackgroundProperty, value);
    }

    private static ControlTemplate BuildTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "Bd");
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new TemplateBindingExtension(CornerRadiusProperty));
        border.SetResourceReference(Border.BorderBrushProperty, "ToolbarInteractionBorder");
        border.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetResourceReference(EffectProperty, "ToolbarContentHalo");
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(HorizontalContentAlignmentProperty));
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, new TemplateBindingExtension(VerticalContentAlignmentProperty));
        presenter.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(PaddingProperty));
        var content = presenter;
        foreach (string key in ToolbarAppearance.HaloKeys.Skip(1))
        {
            var wrapper = new FrameworkElementFactory(typeof(Border));
            wrapper.SetResourceReference(EffectProperty, key);
            wrapper.AppendChild(content);
            content = wrapper;
        }
        border.AppendChild(content);

        var template = new ControlTemplate(typeof(FloatingToolbarButton)) { VisualTree = border };

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BorderThicknessProperty, new DynamicResourceExtension("ToolbarHoverThickness"), "Bd"));
        hover.Setters.Add(new Setter(
            Border.BackgroundProperty,
            new System.Windows.Data.Binding(nameof(HoverBackground)) { RelativeSource = RelativeSource.TemplatedParent },
            "Bd"));
        template.Triggers.Add(hover);

        var pressed = new Trigger { Property = IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Border.BorderThicknessProperty, new DynamicResourceExtension("ToolbarPressedThickness"), "Bd"));
        pressed.Setters.Add(new Setter(
            Border.BackgroundProperty,
            new System.Windows.Data.Binding(nameof(PressedBackground)) { RelativeSource = RelativeSource.TemplatedParent },
            "Bd"));
        template.Triggers.Add(pressed);

        var disabled = new Trigger { Property = IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(Border.BackgroundProperty,
            new System.Windows.Data.Binding(nameof(Background)) { RelativeSource = RelativeSource.TemplatedParent }, "Bd"));
        disabled.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(1), "Bd"));
        disabled.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("ToolbarDisabledBrush"), "Bd"));
        template.Triggers.Add(disabled);

        template.Seal();
        return template;
    }
}
