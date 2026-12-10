using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OddSnap.Helpers;
using OddSnap.Models;
using OddSnap.Services;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.Windows.Shapes.Path;

namespace OddSnap.UI;

/// <summary>
/// Lists the floating toolbar's buttons with move up, move down and remove, plus every button
/// that can be added. Shared by the toolbar's Customize window and the Settings page.
/// </summary>
internal sealed class FloatingToolbarButtonsEditor : StackPanel
{
    private const string GlyphFont = "Segoe Fluent Icons, Segoe MDL2 Assets";
    private readonly AppSettings _settings;
    private readonly StackPanel _current = new();
    private readonly StackPanel _available = new();
    private readonly TextBlock _emptyText = new();

    public FloatingToolbarButtonsEditor(AppSettings settings)
    {
        _settings = settings;
        Orientation = Orientation.Vertical;

        Children.Add(CreateSectionLabel(T("On the toolbar"), new Thickness(0, 0, 0, 6)));
        _emptyText.Text = T("No buttons yet. Add some below.");
        _emptyText.Margin = new Thickness(4, 4, 4, 8);
        _emptyText.FontSize = 13;
        _emptyText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Children.Add(_emptyText);
        Children.Add(_current);

        Children.Add(CreateSectionLabel(T("Add buttons"), new Thickness(0, 18, 0, 6)));
        Children.Add(_available);

        var reset = new Wpf.Ui.Controls.Button
        {
            Content = T("Reset"),
            ToolTip = T("Restore the default buttons."),
            MinWidth = 82,
            Margin = new Thickness(0, 14, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(reset, T("Reset"));
        reset.Click += (_, _) => Commit(null);
        Children.Add(reset);

        Reload();
    }

    public event Action? Changed;

    public void Reload()
    {
        var ids = CurrentIds();
        _current.Children.Clear();
        _available.Children.Clear();
        _emptyText.Visibility = ids.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        for (int i = 0; i < ids.Count; i++)
        {
            if (FloatingToolbarActions.Find(ids[i]) is not { } action)
                continue;

            int index = i;
            var row = CreateRow(action);
            var actions = (StackPanel)((Grid)row.Child).Children[2];
            actions.Children.Add(CreateIconButton(Named("Move {0} up", action), "\uE70E", index > 0, () => Move(index, -1)));
            actions.Children.Add(CreateIconButton(Named("Move {0} down", action), "\uE70D", index < ids.Count - 1, () => Move(index, +1)));
            actions.Children.Add(CreateIconButton(Named("Remove {0}", action), "\uE711", true, () => Remove(index)));
            _current.Children.Add(row);
        }

        foreach (var action in FloatingToolbarActions.All)
        {
            if (ids.Contains(action.Id, StringComparer.OrdinalIgnoreCase))
                continue;

            var row = CreateRow(action);
            var actions = (StackPanel)((Grid)row.Child).Children[2];
            var id = action.Id;
            actions.Children.Add(CreateIconButton(Named("Add {0}", action), "\uE710", true, () => Add(id)));
            _available.Children.Add(row);
        }
    }

    private List<string> CurrentIds()
        => FloatingToolbarActions.NormalizeIds(_settings.FloatingToolbar.ButtonIds) ?? FloatingToolbarActions.DefaultIds.ToList();

    private void Move(int index, int offset)
    {
        var ids = CurrentIds();
        int target = index + offset;
        if (index < 0 || index >= ids.Count || target < 0 || target >= ids.Count)
            return;
        (ids[index], ids[target]) = (ids[target], ids[index]);
        Commit(ids);
    }

    private void Remove(int index)
    {
        var ids = CurrentIds();
        if (index < 0 || index >= ids.Count)
            return;
        ids.RemoveAt(index);
        Commit(ids);
    }

    private void Add(string id)
    {
        var ids = CurrentIds();
        if (!ids.Contains(id, StringComparer.OrdinalIgnoreCase))
            ids.Add(id);
        Commit(ids);
    }

    private void Commit(List<string>? ids)
    {
        _settings.FloatingToolbar.ButtonIds = FloatingToolbarActions.NormalizeIds(ids);
        Reload();
        Changed?.Invoke();
    }

    private static Border CreateRow(FloatingToolbarAction action)
    {
        var card = new Border
        {
            Padding = new Thickness(12, 6, 6, 6),
            Margin = new Thickness(0, 0, 0, 4),
            MinHeight = 44,
            BorderThickness = new Thickness(1),
            SnapsToDevicePixels = true,
        };
        card.SetResourceReference(Border.CornerRadiusProperty, "ControlCornerRadius");
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        AutomationProperties.SetName(card, T(action.Label));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = CreateIcon(action.IconId, action.Kind == FloatingToolbarActionKind.Record ? "SystemFillColorCriticalBrush" : "TextFillColorPrimaryBrush");
        icon.Margin = new Thickness(0, 0, 12, 0);
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var label = new TextBlock
        {
            Text = T(action.Label),
            FontSize = 14,
            FontFamily = UiChrome.UiFontFamily,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(actions, 2);
        grid.Children.Add(actions);

        card.Child = grid;
        return card;
    }

    private static FrameworkElement CreateIcon(string iconId, string brushKey)
    {
        var box = new Grid { Width = 20, Height = 20 };
        if (StreamlineIcons.GetGeometry(iconId) is { } geometry)
        {
            var path = new Path { Data = geometry };
            path.SetResourceReference(Shape.FillProperty, brushKey);
            box.Children.Add(path);
        }

        return new Viewbox { Width = 20, Height = 20, Child = box, VerticalAlignment = VerticalAlignment.Center };
    }

    private static Wpf.Ui.Controls.Button CreateIconButton(string label, string glyph, bool enabled, Action onClick)
    {
        var button = new Wpf.Ui.Controls.Button
        {
            Appearance = Wpf.Ui.Controls.ControlAppearance.Transparent,
            BorderThickness = new Thickness(0),
            Width = 32,
            MinWidth = 32,
            Height = 32,
            Padding = new Thickness(0),
            Margin = new Thickness(2, 0, 0, 0),
            IsEnabled = enabled,
            ToolTip = label,
            Content = new TextBlock
            {
                Text = glyph,
                FontFamily = new System.Windows.Media.FontFamily(GlyphFont),
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => onClick();
        return button;
    }

    private static TextBlock CreateSectionLabel(string text, Thickness margin)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            FontFamily = UiChrome.UiFontFamily,
            Margin = margin,
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        return block;
    }

    private static string T(string text) => LocalizationService.Translate(text);

    /// <summary>"Add Record GIF" rather than a bare "Add", so screen readers say which button it is.</summary>
    private static string Named(string template, FloatingToolbarAction action)
        => string.Format(System.Globalization.CultureInfo.CurrentCulture, T(template), T(action.Label));
}
