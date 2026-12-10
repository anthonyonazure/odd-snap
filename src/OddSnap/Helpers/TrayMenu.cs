using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OddSnap.Helpers;

/// <summary>
/// Tray context menu using the Windows 11 menu style (WPF-UI ContextMenu, loaded app-wide).
/// A tiny invisible host window gives the menu a foreground owner so it dismisses normally.
/// </summary>
internal sealed class TrayMenu
{
    private readonly ContextMenu _menu = new();

    /// <summary>Raised after the menu and its host window have closed.</summary>
    public event Action? Closed;

    /// <summary>Keeps the menu and its submenus out of screen captures (the floating toolbar's menu).</summary>
    public bool ExcludeFromCapture { get; init; }

    public void Add(string text, string? shortcut, BitmapSource? icon, Action onClick)
    {
        var item = new MenuItem { Header = text, InputGestureText = shortcut ?? string.Empty };
        if (icon is not null)
            item.Icon = new System.Windows.Controls.Image { Source = icon, Width = 16, Height = 16 };
        item.Click += (_, _) => onClick();
        _menu.Items.Add(item);
    }

    public void AddCheck(string text, bool isChecked, Action onClick)
    {
        var item = new MenuItem { Header = text, IsCheckable = true, IsChecked = isChecked };
        item.Click += (_, _) => onClick();
        _menu.Items.Add(item);
    }

    /// <summary>A submenu whose items show a check mark on the current choice.</summary>
    public void AddSubmenu(string text, BitmapSource? icon, IEnumerable<(string Text, bool IsChecked, Action OnClick)> items)
    {
        var parent = new MenuItem { Header = text };
        if (icon is not null)
            parent.Icon = new System.Windows.Controls.Image { Source = icon, Width = 16, Height = 16 };
        foreach (var (childText, isChecked, onClick) in items)
        {
            var child = new MenuItem { Header = childText, IsCheckable = true, IsChecked = isChecked };
            child.Click += (_, _) => onClick();
            parent.Items.Add(child);
        }

        parent.SubmenuOpened += (_, _) =>
        {
            if (ExcludeFromCapture && parent.Items.Count > 0 && parent.Items[0] is Visual first)
                parent.Dispatcher.BeginInvoke(() => ExcludePopupOf(first));
        };
        _menu.Items.Add(parent);
    }

    public void AddSeparator() => _menu.Items.Add(new Separator());

    public void ShowAtCursor()
    {
        var host = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = true,
            Topmost = true,
            Width = 0,
            Height = 0,
            Left = -10000,
            Top = -10000,
        };
        host.Show();
        host.Activate();
        SetForegroundWindow(new WindowInteropHelper(host).Handle);

        if (ExcludeFromCapture)
            _menu.Opened += (_, _) => ExcludePopupOf(_menu);
        _menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        _menu.PlacementTarget = host;
        _menu.Closed += (_, _) =>
        {
            host.Close();
            Closed?.Invoke();
        };
        _menu.IsOpen = true;
    }

    private static void ExcludePopupOf(Visual visual)
    {
        if (PresentationSource.FromVisual(visual) is HwndSource source)
            Capture.CaptureWindowExclusion.Apply(source.Handle);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
