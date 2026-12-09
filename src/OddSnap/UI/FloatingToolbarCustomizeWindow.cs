using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OddSnap.Models;
using OddSnap.Services;
using OddSnap.UI.Controls;
using Brushes = System.Windows.Media.Brushes;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace OddSnap.UI;

/// <summary>Choose and order the floating toolbar's buttons; changes apply as they are made.</summary>
internal sealed class FloatingToolbarCustomizeWindow : Window
{
    private readonly FloatingToolbarButtonsEditor _editor;

    public FloatingToolbarCustomizeWindow(AppSettings settings)
    {
        Title = T("Customize capture toolbar");
        var area = PopupWindowHelper.GetCurrentWorkArea();
        Width = Math.Min(460, area.Width - 24);
        MinWidth = Math.Min(360, Width);
        Height = Math.Min(680, area.Height - 24);
        MinHeight = Math.Min(360, Height);
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + Math.Max(12, (area.Height - Height) / 2);
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.CanResize;
        SetResourceReference(FontFamilyProperty, "UiFontFamily");

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var titleBar = new OddSnapTitleBar { Title = "OddSnap" };
        titleBar.MinimizeRequested += (_, _) => WindowState = WindowState.Minimized;
        titleBar.CloseRequested += (_, _) => Close();
        layout.Children.Add(titleBar);

        var heading = new TextBlock
        {
            Text = T("Customize capture toolbar"),
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(20, 4, 20, 4),
            TextWrapping = TextWrapping.Wrap,
        };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Grid.SetRow(heading, 1);
        layout.Children.Add(heading);

        _editor = new FloatingToolbarButtonsEditor(settings) { Margin = new Thickness(20, 8, 20, 12) };
        _editor.Changed += () => ButtonsChanged?.Invoke();
        var scroller = new ScrollViewer
        {
            Content = _editor,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(scroller, 2);
        layout.Children.Add(scroller);

        var done = new Wpf.Ui.Controls.Button
        {
            Content = T("Done"),
            Appearance = Wpf.Ui.Controls.ControlAppearance.Primary,
            MinWidth = 96,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(20, 8, 20, 16),
        };
        AutomationProperties.SetName(done, T("Done"));
        done.Click += (_, _) => Close();
        Grid.SetRow(done, 3);
        layout.Children.Add(done);

        var border = new Border { Child = layout, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
        border.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush");
        Content = border;
        OddSnapWindowChrome.Apply(this);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
                return;
            e.Handled = true;
            Close();
        };
    }

    public event Action? ButtonsChanged;

    /// <summary>Shows changes made elsewhere (the Settings page) while this window is open.</summary>
    public void Reload() => _editor.Reload();

    private static string T(string text) => LocalizationService.Translate(text);
}
