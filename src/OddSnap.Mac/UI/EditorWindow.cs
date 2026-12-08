using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using OddSnap.Mac.Capture;
using OddSnap.Mac.Editing;
using OddSnap.Mac.Services;

namespace OddSnap.Mac.UI;

/// <summary>
/// A simple markup editor for one capture: pen, highlighter, arrow, box and redact, with undo.
/// Done writes the marks into the capture's file and copies the result.
/// </summary>
internal sealed class EditorWindow : Window
{
    private static readonly (string Name, Color Color)[] Palette =
    [
        ("Red", Color.FromRgb(0xE5, 0x39, 0x35)),
        ("Yellow", Color.FromRgb(0xFD, 0xD8, 0x35)),
        ("Green", Color.FromRgb(0x43, 0xA0, 0x47)),
        ("Blue", Color.FromRgb(0x1E, 0x88, 0xE5)),
        ("Black", Color.FromRgb(0x11, 0x11, 0x11)),
        ("White", Color.FromRgb(0xFA, 0xFA, 0xFA)),
    ];

    private readonly AppController _controller;
    private readonly AnnotationCanvas _canvas;
    private readonly Dictionary<EditorTool, ToggleButton> _toolButtons = [];
    private readonly List<Border> _swatches = [];
    private readonly TextBlock _status;
    private readonly Button _undo;
    private readonly Button _redo;
    private CaptureOutput _output;

    public EditorWindow(AppController controller, CaptureOutput output)
    {
        _controller = controller;
        _output = output;
        Title = Path.GetFileName(output.FilePath);
        Icon = Ui.AppIcon();
        MinWidth = 640;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.CloseOnCommandW(this);
        SizeToFit(output);

        var bitmap = Ui.LoadBitmap(output.Png);
        _canvas = new AnnotationCanvas(bitmap, output.Width, output.Height)
        {
            Thickness = Math.Max(3, Math.Round(Math.Max(output.Width, output.Height) / 400.0)),
        };
        _canvas.Changed += UpdateState;

        // The tools as one segmented control with symbols, as in Preview's markup toolbar.
        var toolStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        toolStrip.Children.Add(Tool(EditorTool.Arrow, "tool-arrow", "Arrow (A)"));
        toolStrip.Children.Add(Tool(EditorTool.Rectangle, "tool-rect", "Rectangle (R)"));
        toolStrip.Children.Add(Tool(EditorTool.Pen, "tool-pen", "Pen (P)"));
        toolStrip.Children.Add(Tool(EditorTool.Highlighter, "tool-highlighter", "Highlighter (H)"));
        toolStrip.Children.Add(Tool(EditorTool.Redact, "tool-redact", "Redact with a solid box (X)"));
        var tools = Ui.Themed(new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(2), Child = toolStrip }, Border.BackgroundProperty, "OsSelectedBrush");

        var colors = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var (name, color) in Palette)
            colors.Children.Add(Swatch(name, color));

        var baseThickness = _canvas.Thickness;
        var widths = Ui.Popup(["Thin", "Medium", "Thick"], 1, i => _canvas.Thickness = baseThickness * (i switch { 0 => 0.5, 2 => 2.0, _ => 1.0 }), 100, "Line thickness");
        ToolTip.SetTip(widths, "Line thickness");

        _undo = IconButton("undo", "Undo (⌘Z)", _canvas.Undo);
        _redo = IconButton("redo", "Redo (⇧⌘Z)", _canvas.Redo);

        var actions = Ui.Row(
            Ui.Button("Copy", Copy, tip: "Copy (⌘C)"),
            Ui.Button("Save As…", () => _ = SaveAsAsync()),
            Ui.Button("Done", Done, primary: true, tip: "Save into the capture's file and copy (⌘S)"));

        // Tools wrap onto a second line in a narrow window; the actions sit at the bottom right,
        // so Done can never be pushed off the edge.
        var toolbarRow = new WrapPanel { ItemSpacing = 10, LineSpacing = 8 };
        foreach (var part in new Control[] { tools, colors, widths, Ui.Row(_undo, _redo) })
        {
            part.VerticalAlignment = VerticalAlignment.Center;
            toolbarRow.Children.Add(part);
        }

        var toolbar = Ui.Themed(new Border { Padding = new Thickness(14, 9), BorderThickness = new Thickness(0, 0, 0, 0.5), Child = toolbarRow }, Border.BorderBrushProperty, "OsSeparatorBrush");

        _status = Ui.Caption($"{output.Width} × {output.Height} pixels");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.TextWrapping = TextWrapping.NoWrap;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        var bottomRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(actions, Dock.Right);
        bottomRow.Children.Add(actions);
        _status.Margin = new Thickness(0, 0, 12, 0);
        bottomRow.Children.Add(_status);
        var bottom = Ui.Themed(new Border { Padding = new Thickness(14, 9), BorderThickness = new Thickness(0, 0.5, 0, 0), Child = bottomRow }, Border.BorderBrushProperty, "OsSeparatorBrush");

        var canvasHost = Ui.Themed(new Border
        {
            Child = _canvas,
            Padding = new Thickness(16),
        }, Border.BackgroundProperty, "OsCanvasBrush");

        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(toolbar);
        root.Children.Add(bottom);
        root.Children.Add(canvasHost);
        Content = root;

        SelectTool(EditorTool.Arrow);
        SelectColor(Palette[0].Color);
        UpdateState();
        KeyDown += OnKeyDown;
        Opened += (_, _) => _canvas.Focus();
    }

    private void SizeToFit(CaptureOutput output)
    {
        var screen = Screens.Primary;
        var maxWidth = screen is null ? 1200 : screen.WorkingArea.Width / screen.Scaling * 0.85;
        var maxHeight = screen is null ? 800 : screen.WorkingArea.Height / screen.Scaling * 0.85;
        // A Retina capture has two pixels per point; show it at its on-screen size when it fits.
        var pointScale = screen?.Scaling ?? 2;
        var chromeHeight = 130;
        var fit = AnnotationGeometry.FitRect(
            new Size(output.Width / pointScale, output.Height / pointScale),
            new Size(maxWidth - 24, maxHeight - chromeHeight - 24));
        Width = Math.Max(MinWidth, fit.Width + 24);
        Height = Math.Max(MinHeight, fit.Height + chromeHeight + 24);
    }

    private ToggleButton Tool(EditorTool tool, string symbol, string tip)
    {
        var button = new ToggleButton
        {
            Content = Ui.Symbol(_controller.SymbolPath(symbol), 15),
            Padding = new Thickness(9, 3),
            MinHeight = 24,
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(0),
        };
        ToolTip.SetTip(button, L.T(tip));
        Avalonia.Automation.AutomationProperties.SetName(button, L.T(tip));
        button.Click += (_, _) => SelectTool(tool);
        _toolButtons[tool] = button;
        return button;
    }

    private Button IconButton(string symbol, string tip, Action run)
    {
        var button = new Button { Content = Ui.Symbol(_controller.SymbolPath(symbol), 14), Padding = new Thickness(8, 4), MinWidth = 0 };
        ToolTip.SetTip(button, L.T(tip));
        Avalonia.Automation.AutomationProperties.SetName(button, L.T(tip));
        button.Click += (_, _) => run();
        return button;
    }

    private Border Swatch(string name, Color color)
    {
        var swatch = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(color),
            BorderThickness = new Thickness(2),
            BorderBrush = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Tag = color,
        };
        ToolTip.SetTip(swatch, name);
        Avalonia.Automation.AutomationProperties.SetName(swatch, name);
        swatch.PointerPressed += (_, _) => SelectColor(color);
        _swatches.Add(swatch);
        return swatch;
    }

    private void SelectTool(EditorTool tool)
    {
        _canvas.Tool = tool;
        foreach (var (key, button) in _toolButtons)
            button.IsChecked = key == tool;
    }

    private void SelectColor(Color color)
    {
        _canvas.Color = color;
        foreach (var swatch in _swatches)
            swatch.BorderBrush = swatch.Tag is Color c && c == color ? Brushes.DodgerBlue : new SolidColorBrush(Color.FromArgb(80, 128, 128, 128));
    }

    private void UpdateState()
    {
        _undo.IsEnabled = _canvas.CanUndo;
        _redo.IsEnabled = _canvas.CanRedo;
    }

    private byte[] RenderResult()
    {
        if (!_canvas.HasChanges)
            return _output.Png;
        return PngDensity.WithPhys(_canvas.ExportPng(), PngDensity.ReadPhys(_output.Png));
    }

    private void Copy()
    {
        _status.Text = _controller.CopyToClipboard(RenderResult()) ? "Copied to the clipboard." : "The clipboard refused the image.";
    }

    private void Done()
    {
        try
        {
            var copy = _controller.Settings.AfterCapture != AfterCaptureAction.PreviewOnly;
            if (_canvas.HasChanges)
                _output = _controller.SaveEdited(_output, RenderResult(), copy);
            else if (copy)
                _controller.CopyToClipboard(_output.Png);
            Close();
        }
        catch (Exception ex)
        {
            MacLog.Error("editor", ex, "Saving the edit failed.");
            _status.Text = "The edit couldn't be saved: " + ex.Message;
        }
    }

    private async Task SaveAsAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Screenshot",
            SuggestedFileName = Path.GetFileNameWithoutExtension(_output.FilePath) + ".png",
            DefaultExtension = "png",
            FileTypeChoices =
            [
                new FilePickerFileType("PNG image") { Patterns = ["*.png"] },
                new FilePickerFileType("JPEG image") { Patterns = ["*.jpg", "*.jpeg"] },
            ],
        });
        var path = file?.TryGetLocalPath();
        if (path is null)
            return;
        try
        {
            var format = path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                ? MacImageFormat.Jpeg
                : MacImageFormat.Png;
            ImageFiles.Write(RenderResult(), path, format, _controller.Settings.JpegQuality);
            _status.Text = $"Saved as {Path.GetFileName(path)}.";
        }
        catch (Exception ex)
        {
            MacLog.Error("editor", ex, "Save As failed.");
            _status.Text = "That file couldn't be saved.";
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        var command = e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.Z when command && shift:
                _canvas.Redo();
                break;
            case Key.Z when command:
                _canvas.Undo();
                break;
            case Key.C when command:
                Copy();
                break;
            case Key.S when command:
                Done();
                break;
            case Key.W when command:
                Close();
                break;
            case Key.A when !command:
                SelectTool(EditorTool.Arrow);
                break;
            case Key.R when !command:
                SelectTool(EditorTool.Rectangle);
                break;
            case Key.P when !command:
                SelectTool(EditorTool.Pen);
                break;
            case Key.H when !command:
                SelectTool(EditorTool.Highlighter);
                break;
            case Key.X when !command:
                SelectTool(EditorTool.Redact);
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
