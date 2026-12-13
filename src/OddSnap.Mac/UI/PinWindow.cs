using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using OddSnap.Mac.Capture;
using OddSnap.Mac.Services;

namespace OddSnap.Mac.UI;

/// <summary>
/// A capture pinned to the screen: it floats above other windows at its real size, where it was
/// taken when that is known. Drag to move it; Esc, a double-click or its close button closes it;
/// a right-click offers Copy, Markup and Close.
/// </summary>
internal sealed class PinWindow : Window
{
    private readonly CaptureOutput _output;

    public PinWindow(AppController controller, CaptureOutput output)
    {
        _output = output;
        Title = "OddSnap pin";
        ShowInTaskbar = false;
        CanResize = false;
        Topmost = true;
        SystemDecorations = SystemDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        var (width, height) = PointSize(output, Screens.Primary?.WorkingArea, Screens.Primary?.Scaling ?? 1);
        Width = width;
        Height = height;

        var image = new Image { Source = Ui.LoadBitmap(output.Png), Stretch = Stretch.Uniform, Width = width, Height = height };
        var close = new Button
        {
            Content = "✕",
            Padding = new Thickness(6, 1),
            Margin = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Color.FromArgb(200, 30, 30, 30)),
            Foreground = Brushes.White,
            CornerRadius = new CornerRadius(10),
            IsVisible = false,
        };
        Avalonia.Automation.AutomationProperties.SetName(close, "Close the pin");
        close.Click += (_, _) => Close();
        var frame = new Border
        {
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(140, 128, 128, 128)),
            Child = new Grid { Children = { image, close } },
        };
        Content = frame;

        var menu = new ContextMenu();
        void Add(string title, Action run)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }

        Add(L.T("Copy"), () => controller.CopyToClipboard(output.Png));
        Add(L.T("Markup"), () =>
        {
            controller.OpenEditor(output);
            Close();
        });
        Add(L.T("Close"), Close);
        frame.ContextMenu = menu;

        PointerEntered += (_, _) => close.IsVisible = true;
        PointerExited += (_, _) => close.IsVisible = false;
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not Button)
            {
                if (e.ClickCount >= 2)
                    Close();
                else
                    BeginMoveDrag(e);
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close();
        };
    }

    /// <summary>Shows the pin over the place it was captured, or centred on the main display.</summary>
    public void ShowPinned()
    {
        var screens = Screens.All.Select(s => new ScreenPlacement.ScreenInfo(s.Bounds, s.WorkingArea, s.Scaling)).ToList();
        if (_output.Area is { } area && ScreenPlacement.AtArea(area, screens, Width, Height) is { } position)
            Position = position;
        else
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Show();
        Activate();
    }

    /// <summary>
    /// The pin's size in points: the capture's pixels at the scale it was taken (from its place on
    /// screen, or the density saved in the PNG), no larger than most of the screen.
    /// </summary>
    internal static (double Width, double Height) PointSize(CaptureOutput output, PixelRect? workingArea, double scaling)
    {
        var pixelsPerPoint = output.Area is { Width: > 0 } area
            ? output.Width / area.Width
            : PngDensity.ReadPhys(output.Png) is { Length: >= 8 } phys
                ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(phys) * 0.0254 / 72.0
                : 1;
        pixelsPerPoint = pixelsPerPoint is > 0.5 and < 8 ? pixelsPerPoint : 1;
        var width = output.Width / pixelsPerPoint;
        var height = output.Height / pixelsPerPoint;
        if (workingArea is { } work && scaling > 0)
        {
            var fit = Math.Min(1, Math.Min(work.Width / scaling * 0.8 / width, work.Height / scaling * 0.8 / height));
            width *= fit;
            height *= fit;
        }

        return (Math.Max(40, width), Math.Max(40, height));
    }
}
