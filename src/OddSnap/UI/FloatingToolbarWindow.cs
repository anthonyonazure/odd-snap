using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using OddSnap.Capture;
using OddSnap.Helpers;
using OddSnap.Models;
using OddSnap.Native;
using OddSnap.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;
using Screen = System.Windows.Forms.Screen;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace OddSnap.UI;

/// <summary>
/// The floating capture toolbar: a small always-available window of capture buttons. It never
/// takes focus (so "Active window" still captures the app you were in), Windows keeps it out of
/// every screenshot and recording, and it can be a horizontal strip, a vertical strip, a dial
/// or a panel. Its state lives in <see cref="AppSettings.FloatingToolbar"/>.
/// </summary>
internal sealed class FloatingToolbarWindow : Window
{
    /// <summary>
    /// Set ODDSNAP_CAPTURE_SELF=1 to let the toolbar appear in captures, only to photograph it.
    /// </summary>
    public static bool CaptureSelfForPhotos { get; } =
        string.Equals(Environment.GetEnvironmentVariable("ODDSNAP_CAPTURE_SELF"), "1", StringComparison.Ordinal);

    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;
    private const uint SwpNoZOrder = 0x0004;
    private static readonly IntPtr HwndNoTopmost = new(-2);
    private const double ResizeZone = 6;
    private const double ResizeCorner = 12;
    private const double ScreenMargin = 16;

    // Layered windows let clicks fall through fully transparent pixels, so the resize zones need
    // a sliver of alpha to be grabbable. This is a hit-test surface, not a palette colour.
    private static readonly SolidColorBrush HitTestBrush = CreateHitTestBrush();

    private readonly AppSettings _appSettings;
    private readonly Canvas _root = new();
    private readonly Canvas _canvas = new();
    // Resize zones live apart from the buttons and are moved, never recreated, while a drag holds
    // the mouse: removing the captured element would end the drag.
    private readonly Canvas _zones = new();
    private readonly Dictionary<ToolbarResizeEdge, Shape> _zoneElements = new();
    private FloatingToolbarLayoutResult? _layout;
    private bool _recording;
    private bool _moving;
    private HwndSource? _source;
    private ResizeDrag? _resize;

    public FloatingToolbarWindow(AppSettings appSettings)
    {
        _appSettings = appSettings;
        Title = T("Capture toolbar");
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        SizeToContent = SizeToContent.Manual;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;
        Topmost = Settings.AlwaysOnTop;
        _root.Children.Add(_canvas);
        _root.Children.Add(_zones);
        Content = _root;

        SourceInitialized += OnSourceInitialized;
        PreviewMouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowMenu();
        };
        Theme.Changed += OnThemeChanged;
        ToolbarAppearance.Changed += OnThemeChanged;
        Closed += (_, _) =>
        {
            Theme.Changed -= OnThemeChanged;
            ToolbarAppearance.Changed -= OnThemeChanged;
            _source?.RemoveHook(WndProc);
        };
    }

    public event Action<FloatingToolbarAction>? ActionRequested;
    /// <summary>Pin, always in front, layout, size or position changed; the owner saves settings.</summary>
    public event Action? ToolbarStateChanged;
    public event Action? CustomizeRequested;
    public event Action? SettingsRequested;
    /// <summary>"Close toolbar" on its menu: turns the toolbar off until it is turned on again.</summary>
    public event Action? CloseRequested;
    /// <summary>"Quit" on its menu: closes OddSnap; the toolbar comes back at the next start.</summary>
    public event Action? QuitRequested;

    private FloatingToolbarSettings Settings => _appSettings.FloatingToolbar;

    private IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>True when Windows itself keeps the toolbar out of captures (Windows 10 2004 and later).</summary>
    public bool IsExcludedFromCapture { get; private set; }

    /// <summary>Creates the window off screen, lays it out, moves it to its saved spot, and shows it without focus.</summary>
    public void ShowToolbar()
    {
        new WindowInteropHelper(this).EnsureHandle();
        Relayout();
        MoveToSavedPosition();
        Show();
        // Showing without activation keeps the window's place in the stacking order, which for a
        // toolbar that is not always in front can be behind the active window; open it on top.
        BringToFront();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            Relayout();
            EnsureOnScreen();
            SavePosition();
            BringToFront();
            // The spot may have been corrected (monitor gone, scaling changed); save it.
            ToolbarStateChanged?.Invoke();
        });
    }

    public void SetRecording(bool recording)
    {
        if (_recording == recording)
            return;

        _recording = recording;
        Relayout();
    }

    /// <summary>Rebuilds the buttons from settings (layout, buttons, size, pin, language, theme).</summary>
    public void Relayout()
    {
        ToolbarAppearance.Apply(_canvas, Settings);
        var actions = FloatingToolbarActions.Resolve(Settings.ButtonIds);
        var (maxWidth, maxHeight) = GetWorkAreaInDips();
        var layout = FloatingToolbarGeometry.Compute(
            Settings.Layout,
            actions.Count,
            FloatingToolbarSizing.From(Settings),
            maxWidth,
            maxHeight);
        _layout = layout;
        Topmost = Settings.AlwaysOnTop;
        Title = T("Capture toolbar");

        _canvas.Children.Clear();
        _root.Width = _canvas.Width = _zones.Width = layout.Width;
        _root.Height = _canvas.Height = _zones.Height = layout.Height;
        Width = layout.Width;
        Height = layout.Height;

        AddBackground(layout);
        if (layout.Layout == FloatingToolbarLayout.Panel)
            AddPanelHeader(layout);
        else
            AddHandle(layout);

        if (actions.Count == 0)
        {
            AddAddButtonsButton(layout.Buttons[0], layout);
        }
        else
        {
            for (int i = 0; i < actions.Count && i < layout.Buttons.Count; i++)
                AddActionButton(actions[i], layout.Buttons[i], layout);
        }

        UpdateResizeZones(layout);
    }

    /// <summary>Re-reads monitors and keeps the toolbar fully on screen (after a display change, for example).</summary>
    public void RefreshPlacement()
    {
        if (Handle == IntPtr.Zero)
            return;

        Relayout();
        EnsureOnScreen();
        SavePosition();
    }

    public void ResetSizeAndPosition()
    {
        Settings.ResetSizeAndPosition();
        Relayout();
        MoveToSavedPosition();
        SavePosition();
        ToolbarStateChanged?.Invoke();
    }

    public void SavePosition()
    {
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero || !User32.GetWindowRect(hwnd, out var rect))
            return;

        Settings.PositionX = rect.Left;
        Settings.PositionY = rect.Top;
        try { Settings.MonitorDevice = Screen.FromHandle(hwnd).DeviceName; }
        catch (Exception ex) { AppDiagnostics.LogWarning("capture-toolbar.monitor", "Could not read the toolbar's monitor.", ex); }
    }

    /// <summary>The toolbar's bounds in physical pixels, for diagnostics.</summary>
    public System.Drawing.Rectangle GetScreenBounds()
        => Handle != IntPtr.Zero && User32.GetWindowRect(Handle, out var rect) ? rect.ToRectangle() : System.Drawing.Rectangle.Empty;

    public void BringToFront()
    {
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero)
            return;

        if (!IsVisible)
            Show();
        const uint flags = User32.SWP_NOMOVE | User32.SWP_NOSIZE | User32.SWP_NOACTIVATE;
        // Windows ignores a plain "raise" from an app that is not in the foreground. Becoming
        // topmost always works, and dropping back out of the topmost band lands the window above
        // every normal window, still without taking focus.
        User32.SetWindowPos(hwnd, User32.HWND_TOPMOST, 0, 0, 0, 0, flags);
        if (!Settings.AlwaysOnTop)
            User32.SetWindowPos(hwnd, HwndNoTopmost, 0, 0, 0, 0, flags);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (_resize is not null)
                return;
            // Mid-drag the system move loop owns the position; only refit the buttons.
            if (_moving)
                Relayout();
            else
                RefreshPlacement();
        });
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = Handle;
        PopupWindowHelper.ApplyNoActivateChrome(this);
        Dwm.TrySetWindowCornerPreference(hwnd, Dwm.DWMWCP_DONOTROUND);
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(WndProc);

        if (CaptureSelfForPhotos)
        {
            OddSnapUiCaptureVisibility.Track(this);
            AppDiagnostics.LogInfo("capture-toolbar.exclusion", "ODDSNAP_CAPTURE_SELF=1: the toolbar is allowed in captures for photos.");
        }
        else
        {
            OddSnapUiCaptureVisibility.TrackAlwaysExcluded(this);
        }

        IsExcludedFromCapture = CaptureWindowExclusion.IsExcludedByWindows(hwnd);
        AppDiagnostics.LogInfo("capture-toolbar.exclusion", $"Windows capture exclusion {(IsExcludedFromCapture ? "on" : "off")} for the toolbar.");
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmMouseActivate)
        {
            // Clicking the toolbar must not take focus away from the window being captured.
            handled = true;
            return new IntPtr(MaNoActivate);
        }

        return IntPtr.Zero;
    }

    private void OnThemeChanged()
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(() => { if (IsVisible) Relayout(); });
    }

    // ─── Building the visuals ──────────────────────────────────────────

    private void AddBackground(FloatingToolbarLayoutResult layout)
    {
        Shape surface = layout.Layout == FloatingToolbarLayout.Dial
            ? new Ellipse()
            : new Rectangle { RadiusX = layout.CornerRadius, RadiusY = layout.CornerRadius };
        surface.Width = layout.Width;
        surface.Height = layout.Height;
        surface.StrokeThickness = 1;
        surface.SetResourceReference(Shape.FillProperty, "SolidBackgroundFillColorBaseBrush");
        surface.SetResourceReference(Shape.StrokeProperty, "SurfaceStrokeColorFlyoutBrush");
        surface.MouseLeftButtonDown += (_, e) => BeginMoveOrClick(e, openMenuOnClick: false);
        _canvas.Children.Add(surface);
    }

    private void AddHandle(FloatingToolbarLayoutResult layout)
    {
        var box = layout.Handle;
        var button = new FloatingToolbarButton
        {
            Width = box.Width,
            Height = box.Height,
            CornerRadius = new CornerRadius(layout.Layout == FloatingToolbarLayout.Dial ? box.Width / 2 : layout.ButtonCornerRadius),
            Cursor = Settings.Pinned ? Cursors.Arrow : Cursors.SizeAll,
            ToolTip = CreateToolTip(Settings.Pinned ? T("Pinned. Click for options.") : T("Drag to move. Click for options.")),
        };
        AutomationProperties.SetName(button, T("Capture toolbar"));

        if (layout.Layout == FloatingToolbarLayout.Dial)
        {
            button.SetResourceReference(BackgroundProperty, "ToolbarRestingTileBrush");
            button.Content = Settings.Pinned
                ? CreateIcon("pin", box.Width * 0.42, "AccentFillColorDefaultBrush")
                : CreateLogo(box.Width * 0.46);
        }
        else
        {
            button.Content = Settings.Pinned
                ? CreateIcon("pin", Math.Min(box.Width, box.Height) * 0.7, "AccentFillColorDefaultBrush")
                : CreateGrip(layout.Layout == FloatingToolbarLayout.Vertical);
        }

        // A press on the handle starts a drag; a press without movement opens the menu.
        button.PreviewMouseLeftButtonDown += (_, e) => BeginMoveOrClick(e, openMenuOnClick: true);
        Place(button, box);
    }

    private void AddPanelHeader(FloatingToolbarLayoutResult layout)
    {
        var title = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Background = HitTestBrush,
            Cursor = Settings.Pinned ? Cursors.Arrow : Cursors.SizeAll,
            Width = layout.Handle.Width,
            Height = layout.Handle.Height,
            ToolTip = CreateToolTip(Settings.Pinned ? T("Pinned. Click for options.") : T("Drag to move. Click for options.")),
        };
        var logo = CreateLogo(16);
        title.SetResourceReference(BackgroundProperty, "ToolbarTitleBackground");
        logo.Margin = new Thickness(4, 0, 8, 0);
        logo.VerticalAlignment = VerticalAlignment.Center;
        title.Children.Add(logo);
        if (layout.ShowTitle)
        {
            var text = new TextBlock
            {
                Text = "OddSnap",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                FontFamily = UiChrome.UiFontFamily,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            text.SetResourceReference(TextBlock.BackgroundProperty, "ToolbarTitleBackground");
            title.Children.Add(text);
        }

        title.MouseLeftButtonDown += (_, e) => BeginMoveOrClick(e, openMenuOnClick: true);
        Place(ToolbarAppearance.WrapHalo(title), layout.Handle);

        if (layout.PinButton is { } pinBox)
        {
            var pin = new FloatingToolbarButton
            {
                Width = pinBox.Width,
                Height = pinBox.Height,
                CornerRadius = new CornerRadius(pinBox.Width / 2),
                Content = CreateIcon("pin", 15, Settings.Pinned ? "AccentFillColorDefaultBrush" : "TextFillColorSecondaryBrush"),
                ToolTip = CreateToolTip(Settings.Pinned ? T("Unpin") : T("Pin")),
            };
            if (Settings.Pinned)
                pin.SetResourceReference(BackgroundProperty, "ToolbarRestingTileBrush");
            AutomationProperties.SetName(pin, T("Pin"));
            pin.Click += (_, _) => SetPinned(!Settings.Pinned);
            Place(pin, pinBox);
        }

        if (layout.MenuButton is { } menuBox)
        {
            var menu = new FloatingToolbarButton
            {
                Width = menuBox.Width,
                Height = menuBox.Height,
                CornerRadius = new CornerRadius(menuBox.Width / 2),
                Content = CreateIcon("more", 15, "TextFillColorSecondaryBrush"),
                ToolTip = CreateToolTip(T("Options")),
            };
            AutomationProperties.SetName(menu, T("Options"));
            menu.Click += (_, _) => ShowMenu();
            Place(menu, menuBox);
        }
    }

    private void AddActionButton(FloatingToolbarAction action, ToolbarBox box, FloatingToolbarLayoutResult layout)
    {
        bool stop = _recording && action.IsRecording;
        string label = stop ? T("Stop recording") : T(action.Label);
        string iconId = stop ? "stopSquare" : action.IconId;
        string iconBrush = stop || action.Kind == FloatingToolbarActionKind.Record
            ? "SystemFillColorCriticalBrush"
            : "TextFillColorPrimaryBrush";
        string? hotkey = HotkeyText(action.Id);
        string? delay = action.Kind == FloatingToolbarActionKind.Delay ? DelayText() : null;

        var button = CreateTileButton(box, layout);
        button.ToolTip = CreateToolTip(hotkey is null ? label : $"{label} ({hotkey})");
        AutomationProperties.SetName(button, label);

        if (layout.Layout == FloatingToolbarLayout.Panel)
        {
            string caption = delay ?? hotkey ?? string.Empty;
            button.Content = CreateTileContent(iconId, iconBrush, stop ? T("Stop recording") : T(action.ShortLabel), caption, box);
        }
        else
        {
            var icon = CreateIcon(iconId, box.Width * 0.5, iconBrush);
            button.Content = delay is not null && _appSettings.CaptureDelaySeconds > 0
                ? WithBadge(icon, _appSettings.CaptureDelaySeconds.ToString(System.Globalization.CultureInfo.CurrentCulture), box.Width)
                : icon;
        }

        button.Click += (_, _) => ActionRequested?.Invoke(action);
        Place(button, box);
    }

    private void AddAddButtonsButton(ToolbarBox box, FloatingToolbarLayoutResult layout)
    {
        var button = CreateTileButton(box, layout);
        string label = T("Customize buttons...");
        button.ToolTip = CreateToolTip(label);
        AutomationProperties.SetName(button, label);
        button.Content = layout.Layout == FloatingToolbarLayout.Panel
            ? CreateTileContent("more", "TextFillColorPrimaryBrush", T("Add"), string.Empty, box)
            : CreateIcon("more", box.Width * 0.5, "TextFillColorPrimaryBrush");
        button.Click += (_, _) => CustomizeRequested?.Invoke();
        Place(button, box);
    }

    private static FloatingToolbarButton CreateTileButton(ToolbarBox box, FloatingToolbarLayoutResult layout)
    {
        var button = new FloatingToolbarButton
        {
            Width = box.Width,
            Height = box.Height,
            CornerRadius = new CornerRadius(layout.ButtonCornerRadius),
        };
        if (layout.Layout is FloatingToolbarLayout.Panel or FloatingToolbarLayout.Dial)
        {
            button.SetResourceReference(BackgroundProperty, "ToolbarRestingTileBrush");
            button.SetResourceReference(FloatingToolbarButton.HoverBackgroundProperty, "ControlFillColorSecondaryBrush");
        }

        return button;
    }

    private static FrameworkElement CreateTileContent(string iconId, string iconBrush, string label, string caption, ToolbarBox box)
    {
        double fontSize = Math.Clamp(Math.Round(box.Width * 0.13), 11, 14);
        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Width = box.Width - 8,
        };
        var icon = CreateIcon(iconId, Math.Round(box.Width * 0.26), iconBrush);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.Margin = new Thickness(0, 0, 0, 4);
        stack.Children.Add(icon);

        var text = new TextBlock
        {
            Text = label,
            FontSize = fontSize,
            FontWeight = FontWeights.Medium,
            FontFamily = UiChrome.UiFontFamily,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        stack.Children.Add(text);

        // Room for the hotkey or delay line only on taller tiles.
        if (box.Height >= 70)
        {
            var small = new TextBlock
            {
                Text = string.IsNullOrEmpty(caption) ? " " : caption,
                FontSize = fontSize - 2,
                FontFamily = UiChrome.UiFontFamily,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0),
            };
            small.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            stack.Children.Add(small);
        }

        return stack;
    }

    private static FrameworkElement CreateIcon(string iconId, double size, string brushKey)
    {
        if (StreamlineIcons.GetGeometry(iconId) is not { } geometry)
        {
            var fallback = new TextBlock { Text = iconId[..1].ToUpperInvariant(), FontSize = Math.Max(10, size * 0.7), TextAlignment = TextAlignment.Center };
            fallback.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            return fallback;
        }

        var path = new Path { Data = geometry };
        path.SetResourceReference(Shape.FillProperty, brushKey);
        var box = new Grid { Width = 20, Height = 20 };
        box.Children.Add(path);
        return new Viewbox
        {
            Width = Math.Max(8, size),
            Height = Math.Max(8, size),
            Stretch = Stretch.Uniform,
            Child = box,
            IsHitTestVisible = false,
        };
    }

    private FrameworkElement CreateLogo(double size)
    {
        int pixels = Math.Max(16, (int)Math.Ceiling(size * 2));
        return new System.Windows.Controls.Image
        {
            Source = SystemParameters.HighContrast
                ? ThemedLogo.Square(pixels, System.Windows.SystemColors.WindowTextColor)
                : Settings.Colour == ToolbarColour.Default && Settings.BackgroundOpacity == 1
                    ? ThemedLogo.Square(pixels)
                    : ThemedLogo.Square(pixels, ToolbarAppearance.Foreground(ToolbarAppearance.Background(Settings))),
            Width = size,
            Height = size,
            IsHitTestVisible = false,
        };
    }

    private static FrameworkElement CreateGrip(bool vertical)
    {
        // Six dots, the usual "drag me" mark.
        var grid = new Grid { IsHitTestVisible = false };
        int columns = vertical ? 3 : 2;
        int rows = vertical ? 2 : 3;
        for (int c = 0; c < columns; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        for (int r = 0; r < rows; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < columns; c++)
            {
                var dot = new Ellipse { Width = 3, Height = 3 };
                dot.SetResourceReference(Shape.FillProperty, "TextFillColorTertiaryBrush");
                Grid.SetRow(dot, r);
                Grid.SetColumn(dot, c);
                grid.Children.Add(dot);
            }
        }

        return grid;
    }

    private static FrameworkElement WithBadge(FrameworkElement icon, string text, double buttonSize)
    {
        var grid = new Grid { Width = buttonSize, Height = buttonSize, IsHitTestVisible = false };
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(icon);
        var badge = new TextBlock
        {
            Text = text,
            FontSize = Math.Max(9, buttonSize * 0.24),
            FontWeight = FontWeights.SemiBold,
            FontFamily = UiChrome.UiFontFamily,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, buttonSize * 0.1, buttonSize * 0.06),
        };
        badge.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        grid.Children.Add(badge);
        return grid;
    }

    private static System.Windows.Controls.ToolTip CreateToolTip(string text)
    {
        var tip = new System.Windows.Controls.ToolTip { Content = text };
        // Tooltips are their own windows; keep them out of captures too.
        tip.Opened += (_, _) =>
        {
            if (!CaptureSelfForPhotos && PresentationSource.FromVisual(tip) is HwndSource source)
                CaptureWindowExclusion.Apply(source.Handle);
        };
        return tip;
    }

    private void Place(UIElement element, ToolbarBox box)
    {
        Canvas.SetLeft(element, box.X);
        Canvas.SetTop(element, box.Y);
        _canvas.Children.Add(element);
    }

    private string? HotkeyText(string id)
    {
        var (modifiers, key) = _appSettings.GetToolHotkey(id);
        return key == 0 ? null : HotkeyFormatter.Format(modifiers, key);
    }

    private string DelayText() => _appSettings.CaptureDelaySeconds > 0
        ? string.Format(System.Globalization.CultureInfo.CurrentCulture, T("{0} s"), _appSettings.CaptureDelaySeconds)
        : T("Off");

    // ─── Moving ────────────────────────────────────────────────────────

    private void BeginMoveOrClick(MouseButtonEventArgs e, bool openMenuOnClick)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        e.Handled = true;
        if (Settings.Pinned)
        {
            if (openMenuOnClick)
                ShowMenu();
            return;
        }

        var before = GetScreenBounds();
        _moving = true;
        try
        {
            DragMove();
        }
        catch (InvalidOperationException ex)
        {
            AppDiagnostics.LogWarning("capture-toolbar.drag", "The toolbar could not start a move.", ex);
        }
        finally
        {
            _moving = false;
        }

        var after = GetScreenBounds();
        if (after.Location != before.Location)
        {
            EnsureOnScreen();
            SavePosition();
            ToolbarStateChanged?.Invoke();
        }
        else if (openMenuOnClick)
        {
            ShowMenu();
        }
    }

    private void MoveToSavedPosition()
    {
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero || _layout is null)
            return;

        var dpi = VisualTreeHelper.GetDpi(this);
        var size = new System.Drawing.Size(
            (int)Math.Ceiling(_layout.Width * dpi.DpiScaleX),
            (int)Math.Ceiling(_layout.Height * dpi.DpiScaleY));
        var point = FloatingToolbarPlacement.Resolve(Settings.PositionX, Settings.PositionY, Settings.MonitorDevice, size, GetMonitors());
        User32.SetWindowPos(hwnd, IntPtr.Zero, point.X, point.Y, 0, 0, User32.SWP_NOSIZE | SwpNoZOrder | User32.SWP_NOACTIVATE);
    }

    private void EnsureOnScreen()
    {
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero || !User32.GetWindowRect(hwnd, out var native))
            return;

        var rect = native.ToRectangle();
        var monitors = GetMonitors();
        if (monitors.Count == 0)
            return;

        var target = FloatingToolbarPlacement.MostOverlapping(rect, monitors, out _);
        if (target is null)
        {
            var point = FloatingToolbarPlacement.Resolve(null, null, Settings.MonitorDevice, rect.Size, monitors);
            User32.SetWindowPos(hwnd, IntPtr.Zero, point.X, point.Y, 0, 0, User32.SWP_NOSIZE | SwpNoZOrder | User32.SWP_NOACTIVATE);
            return;
        }

        var clamped = FloatingToolbarPlacement.ClampInto(rect, target.Value.WorkArea);
        if (clamped != rect.Location)
            User32.SetWindowPos(hwnd, IntPtr.Zero, clamped.X, clamped.Y, 0, 0, User32.SWP_NOSIZE | SwpNoZOrder | User32.SWP_NOACTIVATE);
    }

    private static List<ToolbarMonitor> GetMonitors()
    {
        try
        {
            return Screen.AllScreens
                .Select(screen => new ToolbarMonitor(screen.DeviceName, screen.Bounds, screen.WorkingArea, screen.Primary))
                .ToList();
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogWarning("capture-toolbar.monitors", "Could not list monitors.", ex);
            return [];
        }
    }

    private (double Width, double Height) GetWorkAreaInDips()
    {
        try
        {
            var hwnd = Handle;
            var screen = hwnd != IntPtr.Zero ? Screen.FromHandle(hwnd) : (Screen.PrimaryScreen ?? Screen.AllScreens[0]);
            var dpi = VisualTreeHelper.GetDpi(this);
            return (
                Math.Max(120, screen.WorkingArea.Width / dpi.DpiScaleX - 2 * ScreenMargin),
                Math.Max(120, screen.WorkingArea.Height / dpi.DpiScaleY - 2 * ScreenMargin));
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogWarning("capture-toolbar.work-area", "Could not read the work area.", ex);
            return (double.PositiveInfinity, double.PositiveInfinity);
        }
    }

    // ─── Resizing ──────────────────────────────────────────────────────

    private sealed record ResizeDrag(
        ToolbarResizeEdge Edge,
        Point StartCursor,
        System.Drawing.Rectangle StartBounds,
        double StartLeft,
        double StartTop,
        double StartWidth,
        double StartHeight,
        double DpiX,
        double DpiY,
        Shape Zone);

    private void UpdateResizeZones(FloatingToolbarLayoutResult layout)
    {
        _zones.Visibility = Settings.Pinned ? Visibility.Collapsed : Visibility.Visible;
        bool dial = layout.Layout == FloatingToolbarLayout.Dial;
        double w = layout.Width;
        double h = layout.Height;
        var wanted = new Dictionary<ToolbarResizeEdge, (ToolbarBox Box, System.Windows.Input.Cursor Cursor)>();
        if (dial)
        {
            wanted[ToolbarResizeEdge.Rim] = (new ToolbarBox(0, 0, w, h), Cursors.SizeNWSE);
        }
        else
        {
            double sideLength = Math.Max(0, h - 2 * ResizeCorner);
            double topLength = Math.Max(0, w - 2 * ResizeCorner);
            wanted[ToolbarResizeEdge.Left] = (new ToolbarBox(0, ResizeCorner, ResizeZone, sideLength), Cursors.SizeWE);
            wanted[ToolbarResizeEdge.Right] = (new ToolbarBox(w - ResizeZone, ResizeCorner, ResizeZone, sideLength), Cursors.SizeWE);
            wanted[ToolbarResizeEdge.Top] = (new ToolbarBox(ResizeCorner, 0, topLength, ResizeZone), Cursors.SizeNS);
            wanted[ToolbarResizeEdge.Bottom] = (new ToolbarBox(ResizeCorner, h - ResizeZone, topLength, ResizeZone), Cursors.SizeNS);
            wanted[ToolbarResizeEdge.TopLeft] = (new ToolbarBox(0, 0, ResizeCorner, ResizeCorner), Cursors.SizeNWSE);
            wanted[ToolbarResizeEdge.BottomRight] = (new ToolbarBox(w - ResizeCorner, h - ResizeCorner, ResizeCorner, ResizeCorner), Cursors.SizeNWSE);
            wanted[ToolbarResizeEdge.TopRight] = (new ToolbarBox(w - ResizeCorner, 0, ResizeCorner, ResizeCorner), Cursors.SizeNESW);
            wanted[ToolbarResizeEdge.BottomLeft] = (new ToolbarBox(0, h - ResizeCorner, ResizeCorner, ResizeCorner), Cursors.SizeNESW);
        }

        foreach (var edge in _zoneElements.Keys.ToList())
        {
            if (wanted.ContainsKey(edge) || _zoneElements[edge].IsMouseCaptured)
                continue;
            _zones.Children.Remove(_zoneElements[edge]);
            _zoneElements.Remove(edge);
        }

        foreach (var (edge, (box, cursor)) in wanted)
        {
            if (!_zoneElements.TryGetValue(edge, out var zone))
            {
                zone = edge == ToolbarResizeEdge.Rim
                    ? new Ellipse { Stroke = HitTestBrush, StrokeThickness = FloatingToolbarGeometry.DialPadding, Fill = null }
                    : new Rectangle { Fill = HitTestBrush };
                zone.Cursor = cursor;
                zone.ToolTip = CreateToolTip(T("Drag the edge to resize"));
                ToolTipService.SetInitialShowDelay(zone, 900);
                HookResize(zone, edge);
                _zoneElements[edge] = zone;
                _zones.Children.Add(zone);
            }

            zone.Width = Math.Max(0, box.Width);
            zone.Height = Math.Max(0, box.Height);
            zone.Visibility = box.Width > 0 && box.Height > 0 ? Visibility.Visible : Visibility.Collapsed;
            Canvas.SetLeft(zone, box.X);
            Canvas.SetTop(zone, box.Y);
        }
    }

    private void HookResize(Shape zone, ToolbarResizeEdge edge)
    {
        zone.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (Settings.Pinned)
                return;
            var dpi = VisualTreeHelper.GetDpi(this);
            _resize = new ResizeDrag(edge, CursorScreenPosition(), GetScreenBounds(), Left, Top, ActualWidth, ActualHeight, dpi.DpiScaleX, dpi.DpiScaleY, zone);
            zone.CaptureMouse();
        };
        zone.MouseMove += (_, e) =>
        {
            if (_resize is { } drag && ReferenceEquals(drag.Zone, zone) && e.LeftButton == MouseButtonState.Pressed)
                ContinueResize(drag);
        };
        zone.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (zone.IsMouseCaptured)
                zone.ReleaseMouseCapture();
        };
        zone.LostMouseCapture += (_, _) => EndResize();
    }

    private void ContinueResize(ResizeDrag drag)
    {
        var cursor = CursorScreenPosition();
        double dx = (cursor.X - drag.StartCursor.X) / drag.DpiX;
        double dy = (cursor.Y - drag.StartCursor.Y) / drag.DpiY;
        var edge = drag.Edge;

        double proposedWidth = drag.StartWidth;
        double proposedHeight = drag.StartHeight;
        if (edge == ToolbarResizeEdge.Rim)
        {
            // Grow by twice the outward movement, measured from the dial's centre (physical pixels).
            double centreX = drag.StartBounds.Left + drag.StartBounds.Width / 2.0;
            double centreY = drag.StartBounds.Top + drag.StartBounds.Height / 2.0;
            double startDistance = Distance((drag.StartCursor.X - centreX) / drag.DpiX, (drag.StartCursor.Y - centreY) / drag.DpiY);
            double distance = Distance((cursor.X - centreX) / drag.DpiX, (cursor.Y - centreY) / drag.DpiY);
            proposedWidth = proposedHeight = drag.StartWidth + 2 * (distance - startDistance);
        }
        else
        {
            if (edge is ToolbarResizeEdge.Left or ToolbarResizeEdge.TopLeft or ToolbarResizeEdge.BottomLeft)
                proposedWidth -= dx;
            if (edge is ToolbarResizeEdge.Right or ToolbarResizeEdge.TopRight or ToolbarResizeEdge.BottomRight)
                proposedWidth += dx;
            if (edge is ToolbarResizeEdge.Top or ToolbarResizeEdge.TopLeft or ToolbarResizeEdge.TopRight)
                proposedHeight -= dy;
            if (edge is ToolbarResizeEdge.Bottom or ToolbarResizeEdge.BottomLeft or ToolbarResizeEdge.BottomRight)
                proposedHeight += dy;
        }

        var count = Math.Max(1, FloatingToolbarActions.Resolve(Settings.ButtonIds).Count);
        var (maxWidth, maxHeight) = GetWorkAreaInDips();
        var current = FloatingToolbarSizing.From(Settings);
        var next = FloatingToolbarGeometry.Resize(Settings.Layout, count, current, edge, proposedWidth, proposedHeight, maxWidth, maxHeight);
        if (next == current)
            return;

        next.ApplyTo(Settings);
        Relayout();

        // Keep the opposite edge (or the dial's centre) where it was.
        double width = _layout?.Width ?? drag.StartWidth;
        double height = _layout?.Height ?? drag.StartHeight;
        if (edge == ToolbarResizeEdge.Rim)
        {
            Left = drag.StartLeft + (drag.StartWidth - width) / 2;
            Top = drag.StartTop + (drag.StartHeight - height) / 2;
            return;
        }

        if (edge is ToolbarResizeEdge.Left or ToolbarResizeEdge.TopLeft or ToolbarResizeEdge.BottomLeft)
            Left = drag.StartLeft + drag.StartWidth - width;
        if (edge is ToolbarResizeEdge.Top or ToolbarResizeEdge.TopLeft or ToolbarResizeEdge.TopRight)
            Top = drag.StartTop + drag.StartHeight - height;
    }

    private void EndResize()
    {
        if (_resize is null)
            return;

        _resize = null;
        Relayout();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            EnsureOnScreen();
            SavePosition();
            ToolbarStateChanged?.Invoke();
        });
    }

    private Point CursorScreenPosition()
        => User32.GetCursorPos(out var point) ? new Point(point.X, point.Y) : new Point(0, 0);

    private static double Distance(double x, double y) => Math.Sqrt(x * x + y * y);

    // ─── Menu ──────────────────────────────────────────────────────────

    public void SetPinned(bool pinned)
    {
        Settings.Pinned = pinned;
        Relayout();
        SavePosition();
        ToolbarStateChanged?.Invoke();
    }

    public void SetAlwaysOnTop(bool alwaysOnTop)
    {
        Settings.AlwaysOnTop = alwaysOnTop;
        Topmost = alwaysOnTop;
        BringToFront();
        ToolbarStateChanged?.Invoke();
    }

    public void SetLayout(FloatingToolbarLayout layout)
    {
        if (Settings.Layout == layout)
            return;

        Settings.Layout = layout;
        Relayout();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            EnsureOnScreen();
            SavePosition();
            ToolbarStateChanged?.Invoke();
        });
    }

    private void ShowMenu()
    {
        var menu = new TrayMenu { ExcludeFromCapture = !CaptureSelfForPhotos };
        var iconColor = Theme.IsDark ? System.Drawing.Color.FromArgb(235, 255, 255, 255) : System.Drawing.Color.FromArgb(230, 0, 0, 0);
        System.Windows.Media.Imaging.BitmapSource? Icon(string id) => FluentIcons.RenderWpf(id, iconColor, 32);

        menu.AddCheck(T("Pin"), Settings.Pinned, () => SetPinned(!Settings.Pinned));
        menu.AddCheck(T("Always in front"), Settings.AlwaysOnTop, () => SetAlwaysOnTop(!Settings.AlwaysOnTop));
        menu.AddSeparator();
        menu.AddSubmenu(T("Layout"), null,
        [
            (T("Horizontal strip"), Settings.Layout == FloatingToolbarLayout.Horizontal, () => SetLayout(FloatingToolbarLayout.Horizontal)),
            (T("Vertical strip"), Settings.Layout == FloatingToolbarLayout.Vertical, () => SetLayout(FloatingToolbarLayout.Vertical)),
            (T("Dial"), Settings.Layout == FloatingToolbarLayout.Dial, () => SetLayout(FloatingToolbarLayout.Dial)),
            (T("Panel"), Settings.Layout == FloatingToolbarLayout.Panel, () => SetLayout(FloatingToolbarLayout.Panel)),
        ]);
        menu.Add(T("Customize buttons..."), null, Icon("more"), () => CustomizeRequested?.Invoke());
        menu.Add(T("Reset size and position"), null, null, ResetSizeAndPosition);
        menu.AddSeparator();
        menu.Add(T("Settings"), null, Icon("gear"), () => SettingsRequested?.Invoke());
        menu.Add(T("Close toolbar"), null, Icon("close"), () => CloseRequested?.Invoke());
        menu.Add(T("Quit"), null, null, () => QuitRequested?.Invoke());
        // Closing the menu hands focus back to the previous window, which would cover a toolbar
        // that is not always in front; lift it back up without taking focus.
        menu.Closed += () => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, BringToFront);
        menu.ShowAtCursor();
    }

    private static SolidColorBrush CreateHitTestBrush()
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(1, 0, 0, 0));
        brush.Freeze();
        return brush;
    }

    private static string T(string text) => LocalizationService.Translate(text);
}
