using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Automation;
using System.Windows.Controls;
using OddSnap.Helpers;
using OddSnap.Capture;
using OddSnap.Models;
using OddSnap.Native;
using OddSnap.Services;
using OddSnap.UI;
using Xunit;
using Forms = System.Windows.Forms;

namespace OddSnap.Tests;

[Collection("Isolated window capture")]
public sealed partial class CaptureLaunchFocusTests(ITestOutputHelper output)
{
    [Fact]
    public async Task LaunchRoutesRememberApplicationBeforeOwnUiAndFreezeItAcrossDelay()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("ODDSNAP_IT_WINDOW_CAPTURE") == "1"
            && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
            && Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted",
            "Launch fixtures run only on disposable Windows runners.");
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var originalEntryAssembly = Assembly.GetEntryAssembly();
            // .NET's hosting API makes pack://application resources resolve exactly
            // as they do when OddSnap.exe, rather than testhost.exe, is the entry point.
            Assembly.SetEntryAssembly(typeof(App).Assembly);
            using var host = new Forms.Form { Text = "Launch test host" };
            host.Shown += async (_, _) =>
            {
                App? app = null;
                SettingsWindow? settingsWindow = null;
                FloatingToolbarWindow? toolbar = null;
                Process? first = null;
                Process? second = null;
                IntPtr explorerWindow = IntPtr.Zero;
                try
                {
                    app = new CaptureTestApp { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                    LoadApplicationResources(app);
                    using var settings = new SettingsService(System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"launch-{Guid.NewGuid():N}.json"));
                    settings.Settings.CaptureUnfocusedWindows = false;
                    settings.Settings.CaptureDelaySeconds = 10; // A supported delay, preserved by Settings normalization.
                    settings.Settings.TrayLeftClickAction = TrayIconAction.AreaCapture;
                    Set(app, "_settingsService", settings);
                    using var tracker = new CaptureFocusTracker();
                    Set(app, "_captureFocusTracker", tracker);
                    Invoke(app, "ConfigureTrayIcon");
                    var tray = Get<TrayIcon>(app, "_trayIcon");
                    using var history = new HistoryService();
                    using var index = new ImageSearchIndexService();
                    settingsWindow = new SettingsWindow(settings, history, index);
                    Set(app, "_settingsWindow", settingsWindow);
                    toolbar = new FloatingToolbarWindow(settings.Settings);
                    Set(app, "_captureToolbarWindow", toolbar);
                    toolbar.ActionRequested += action => Invoke(app, "OnCaptureToolbarAction", action);

                    first = StartApplication("First capture application");
                    second = StartApplication("Second capture application");
                    var firstWindow = await WindowOf(first);
                    var secondWindow = await WindowOf(second);
                    Assert.Same(settings, Get<SettingsService>(app, "_settingsService"));
                    Assert.True(CaptureFocusTracker.IsApplicationWindow(firstWindow));
                    Assert.False(CaptureFocusTracker.IsApplicationWindow(host.Handle));
                    Assert.False(CaptureFocusTracker.IsApplicationWindow(GetShellWindow()));
                    var taskbar = FindWindowW("Shell_TrayWnd", null);
                    Assert.NotEqual(IntPtr.Zero, taskbar);
                    Assert.False(CaptureFocusTracker.IsApplicationWindow(taskbar));

                    foreach (bool settingsOpen in new[] { false, true })
                    {
                        foreach (string route in new[] { "shortcut", "floating toolbar", "tray icon", "tray menu" })
                        {
                            host.Activate();
                            Assert.True(User32.SetForegroundWindow(firstWindow));
                            await Task.Delay(200); // Deliver the native foreground WinEvent.
                            Assert.Equal(firstWindow, User32.GetForegroundWindow());
                            if (settingsOpen)
                            {
                                settingsWindow.Show();
                                settingsWindow.Activate();
                                await Task.Delay(150);
                                Assert.Equal(new System.Windows.Interop.WindowInteropHelper(settingsWindow).Handle, User32.GetForegroundWindow());
                            }
                            else settingsWindow.Hide();

                            switch (route)
                            {
                                case "shortcut":
                                    Invoke(app, "OnHotkeyPressed");
                                    break;
                                case "floating toolbar":
                                    toolbar.ShowToolbar();
                                    Invoke(app, "OnCaptureToolbarAction", new FloatingToolbarAction("rect", "Rectangle", "Rectangle", "rect", FloatingToolbarActionKind.Overlay, CaptureMode.Rectangle));
                                    break;
                                case "tray icon":
                                    User32.SetForegroundWindow(taskbar);
                                    await Task.Delay(100);
                                    await TryOpenHiddenIconsFlyout(taskbar);
                                    Assert.Equal(firstWindow, tracker.WindowAtRequest());
                                    Invoke(tray, "HandleMouseClick", Forms.MouseButtons.Left);
                                    break;
                                case "tray menu":
                                    await TryOpenHiddenIconsFlyout(taskbar);
                                    Assert.Equal(firstWindow, tracker.WindowAtRequest());
                                    var menu = (TrayMenu)Invoke(tray, "BuildMenu")!;
                                    menu.ShowAtCursor();
                                    await Task.Delay(150);
                                    Assert.NotEqual(firstWindow, User32.GetForegroundWindow());
                                    var contextMenu = Get<ContextMenu>(menu, "_menu");
                                    var item = Assert.IsType<MenuItem>(contextMenu.Items[0]);
                                    ((IInvokeProvider)new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)).Invoke();
                                    await Task.Delay(200); // WPF defers Click until after closing the menu.
                                    break;
                            }

                            Assert.Equal(firstWindow, Get<IntPtr>(app, "_captureStartWindow"));
                            Assert.True(Get<object?>(app, "_captureDelayTimer") is not null,
                                $"{route}, Settings open={settingsOpen}: no countdown (delay={settings.Settings.CaptureDelaySeconds}).");
                            Assert.True(User32.SetForegroundWindow(secondWindow));
                            await Task.Delay(150);
                            Assert.Equal(secondWindow, tracker.WindowAtRequest());
                            Assert.Equal(firstWindow, Get<IntPtr>(app, "_captureStartWindow"));
                            // Exercise the actual countdown completion with acquisition replaced by an observation.
                            Invoke(app, "CancelCaptureDelay");
                            settings.Settings.CaptureDelaySeconds = 3;
                            var delayed = new TaskCompletionSource<IntPtr>(TaskCreationOptions.RunContinuationsAsynchronously);
                            Invoke(app, "LaunchWithDelay", (Action)(() => delayed.SetResult(Get<IntPtr>(app, "_captureStartWindow"))));
                            Assert.Equal(firstWindow, await delayed.Task.WaitAsync(TimeSpan.FromSeconds(8)));
                            settings.Settings.CaptureDelaySeconds = 10;
                            Invoke(app, "ResetCapturing");
                            toolbar.Hide();
                            settingsWindow.Hide();
                        }
                    }

                    // Real File Explorer remains a selectable application, including
                    // the Settings -> shell overflow -> tray menu launch sequence.
                    explorerWindow = await OpenFileExplorer();
                    Assert.True(User32.SetForegroundWindow(explorerWindow));
                    await Task.Delay(200);
                    Assert.True(CaptureFocusTracker.IsApplicationWindow(explorerWindow));
                    Assert.Equal(explorerWindow, tracker.WindowAtRequest());
                    var screen = Forms.SystemInformation.VirtualScreen;
                    var frame = Dwm.GetExtendedFrameBounds(explorerWindow);
                    WindowDetector.SnapshotWindows(screen, explorerWindow);
                    var explorerPoint = new System.Drawing.Point(frame.Left + frame.Width / 2 - screen.Left,
                        frame.Top + frame.Height / 2 - screen.Top);
                    Assert.Equal(explorerWindow, WindowDetector.GetSnapshotTarget(explorerPoint, screen)?.Handle);
                    WindowDetector.ClearSnapshot();
                    settingsWindow.Show();
                    settingsWindow.Activate();
                    await Task.Delay(150);
                    await TryOpenHiddenIconsFlyout(taskbar);
                    var explorerMenu = (TrayMenu)Invoke(tray, "BuildMenu")!;
                    explorerMenu.ShowAtCursor();
                    await Task.Delay(150);
                    var explorerItem = Assert.IsType<MenuItem>(Get<ContextMenu>(explorerMenu, "_menu").Items[0]);
                    ((IInvokeProvider)new MenuItemAutomationPeer(explorerItem).GetPattern(PatternInterface.Invoke)).Invoke();
                    await Task.Delay(200);
                    Assert.Equal(explorerWindow, Get<IntPtr>(app, "_captureStartWindow"));
                    Invoke(app, "CancelCaptureDelay");
                    Invoke(app, "ResetCapturing");
                    settingsWindow.Hide();
                    output.WriteLine("File Explorer remained remembered and hit-selectable; its Settings-open tray menu route passed.");

                    // Minimization invalidates the last application, without falling
                    // back to the earlier Explorer/first application still available.
                    Assert.True(User32.SetForegroundWindow(secondWindow));
                    await Task.Delay(150);
                    Assert.Equal(secondWindow, tracker.WindowAtRequest());
                    host.Activate();
                    User32.ShowWindow(secondWindow, 6); // SW_MINIMIZE
                    await Task.Delay(150);
                    Assert.True(User32.IsIconic(secondWindow));
                    Assert.False(CaptureFocusTracker.IsApplicationWindow(secondWindow));
                    Assert.Equal(IntPtr.Zero, tracker.WindowAtRequest());
                    Invoke(app, "OnHotkeyPressed");
                    Assert.Equal(IntPtr.Zero, Get<IntPtr>(app, "_captureStartWindow"));
                    User32.ShowWindow(secondWindow, 9); // SW_RESTORE
                    Assert.True(User32.SetForegroundWindow(secondWindow));
                    await Task.Delay(150);
                    Assert.Equal(secondWindow, tracker.WindowAtRequest());
                    Assert.Equal(IntPtr.Zero, Get<IntPtr>(app, "_captureStartWindow"));
                    Invoke(app, "CancelCaptureDelay");
                    Invoke(app, "ResetCapturing");
                    output.WriteLine("Minimized application yielded no capture target, even when restored during that countdown; it is eligible for a new request.");

                    // A closed last application is not replaced with Settings or the desktop.
                    host.Activate();
                    second.CloseMainWindow();
                    await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Equal(IntPtr.Zero, tracker.WindowAtRequest());
                    finished.TrySetResult();
                }
                catch (Exception ex) { finished.TrySetException(ex); }
                finally
                {
                    if (app is not null)
                    {
                        Invoke(app, "CancelCaptureDelay");
                        Get<TrayIcon?>(app, "_trayIcon")?.Dispose();
                    }
                    toolbar?.Close();
                    settingsWindow?.Close();
                    WindowDetector.ClearSnapshot();
                    if (explorerWindow != IntPtr.Zero) PostMessageW(explorerWindow, 0x0010, IntPtr.Zero, IntPtr.Zero);
                    foreach (var process in new[] { first, second })
                    {
                        if (process is null) continue;
                        if (!process.HasExited) { process.CloseMainWindow(); if (!process.WaitForExit(3000)) process.Kill(); }
                        process.Dispose();
                    }
                    host.Close();
                    Assembly.SetEntryAssembly(originalEntryAssembly);
                }
            };
            Forms.Application.Run(host);
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(90), TestContext.Current.CancellationToken);
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
    }

    private static Process StartApplication(string title)
    {
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in new[] { "-NoProfile", "-STA", "-Command",
            "Add-Type -AssemblyName System.Windows.Forms; $f = New-Object System.Windows.Forms.Form; $f.Text = '" + title + "'; [System.Windows.Forms.Application]::Run($f)" })
            start.ArgumentList.Add(arg);
        return Process.Start(start)!;
    }

    private async Task TryOpenHiddenIconsFlyout(IntPtr taskbar)
    {
        // Optional native shell coverage: use the exposed accessibility action once,
        // without mouse injection or changing taskbar settings on the runner.
        try
        {
            var button = AutomationElement.FromHandle(taskbar).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty, "Show hidden icons"));
            if (button is null || !button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern))
            {
                output.WriteLine("Hidden-icons flyout: no accessible invoke action on this hosted runner; native overflow interaction not exercised.");
                return;
            }
            ((InvokePattern)pattern).Invoke();
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or ElementNotEnabledException or COMException)
        {
            output.WriteLine($"Hidden-icons flyout: accessibility action unavailable ({ex.GetType().Name}); not forcing shell interaction.");
            return;
        }
        await Task.Delay(200);
        var flyout = FindWindowW("TopLevelWindowForOverflowXamlIsland", null);
        if (flyout == IntPtr.Zero || !User32.IsWindowVisible(flyout))
            flyout = FindWindowW("NotifyIconOverflowWindow", null);
        if (flyout == IntPtr.Zero || !User32.IsWindowVisible(flyout))
        {
            output.WriteLine("Hidden-icons flyout: invoke did not expose a visible known overflow window; not forcing shell interaction.");
            return;
        }
        User32.GetWindowThreadProcessId(flyout, out var process);
        using var owner = Process.GetProcessById(checked((int)process));
        Assert.Equal("explorer", owner.ProcessName, ignoreCase: true);
        Assert.False(CaptureFocusTracker.IsApplicationWindow(flyout));
        output.WriteLine($"Real Explorer-owned overflow was rejected; foreground={User32.GetForegroundWindow() == flyout}.");
    }

    private static async Task<IntPtr> OpenFileExplorer()
    {
        string name = $"OddSnap-focus-{Guid.NewGuid():N}";
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), name);
        System.IO.Directory.CreateDirectory(folder);
        var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
        start.ArgumentList.Add(folder);
        using var launched = Process.Start(start);
        for (int i = 0; i < 100; i++)
        {
            IntPtr found = IntPtr.Zero;
            User32.EnumWindows((window, _) =>
            {
                var title = new char[512];
                int count = User32.GetWindowTextW(window, title, title.Length);
                if (!new string(title, 0, count).Contains(name, StringComparison.Ordinal)) return true;
                var windowClass = new char[256];
                count = User32.GetClassNameW(window, windowClass, windowClass.Length);
                if (new string(windowClass, 0, count) is not ("CabinetWClass" or "ExploreWClass")) return true;
                found = window;
                return false;
            }, IntPtr.Zero);
            if (found != IntPtr.Zero) return found;
            await Task.Delay(100);
        }
        throw new TimeoutException("File Explorer did not show the test folder.");
    }

    private static void LoadApplicationResources(App app)
    {
        // Compiled App.xaml requires its exact root type, so load its unchanged
        // resource dictionary into the subclass that suppresses production startup.
        var document = System.Xml.Linq.XDocument.Load(System.IO.Path.Combine(
            Environment.GetEnvironmentVariable("GITHUB_WORKSPACE")!, "src", "OddSnap", "App.xaml"));
        System.Xml.Linq.XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var root = document.Root!;
        var dictionary = root.Element(presentation + "Application.Resources")!.Elements().Single();
        foreach (var declaration in root.Attributes().Where(attribute => attribute.IsNamespaceDeclaration))
            if (dictionary.Attribute(declaration.Name) is null)
                dictionary.Add(new System.Xml.Linq.XAttribute(declaration));
        dictionary.SetAttributeValue(System.Xml.Linq.XNamespace.Xmlns + "ui", "clr-namespace:Wpf.Ui.Markup;assembly=Wpf.Ui");
        app.Resources = (System.Windows.ResourceDictionary)System.Windows.Markup.XamlReader.Parse(dictionary.ToString());
    }

    private static async Task<IntPtr> WindowOf(Process process)
    {
        for (int i = 0; i < 100; i++)
        {
            process.Refresh();
            if (process.MainWindowHandle != IntPtr.Zero) return process.MainWindowHandle;
            await Task.Delay(100);
        }
        throw new TimeoutException("Application fixture did not show its window.");
    }

    private static object? Invoke(object target, string method, params object[] args) =>
        ReflectionType(target).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
    private static T Get<T>(object target, string field) =>
        (T)ReflectionType(target).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static void Set(object target, string field, object value) =>
        ReflectionType(target).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    private static Type ReflectionType(object target) => target is App ? typeof(App) : target.GetType();

    private sealed class CaptureTestApp : App
    {
        // Application queues OnStartup even when a WinForms loop hosts its dispatcher.
        // Keep the fixture's services instead of running setup and loading disk settings.
        protected override void OnStartup(System.Windows.StartupEventArgs e) { }
        protected override void OnExit(System.Windows.ExitEventArgs e) { }
    }

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetShellWindow();
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr FindWindowW(string className, string? title);
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
