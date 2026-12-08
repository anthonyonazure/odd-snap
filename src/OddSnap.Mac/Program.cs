using Avalonia;
using OddSnap.Mac.Services;

namespace OddSnap.Mac;

internal static class Program
{
    internal static MacPaths Paths { get; private set; } = null!;
    internal static LaunchCommand InitialCommand { get; private set; } = LaunchCommand.Nothing;
    internal static SingleInstance? Instance { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        Paths = MacPaths.ForCurrentUser();
        MacLog.Initialize(Paths.LogDirectory);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                MacLog.Error("crash", ex, "Unhandled error; OddSnap has to close.");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            MacLog.Error("task", e.Exception, "A background task failed.");
            e.SetObserved();
        };
        if (args.Length >= 2 && args[0] == "--self-test")
            return SelfTest.Run(args[1]);
        InitialCommand = LaunchCommand.Parse(args);

        Instance = new SingleInstance(Paths.SocketPath);
        if (Instance.TryForward(args))
        {
            MacLog.Info("startup", "OddSnap is already running; handed the request to it.");
            return 0;
        }

        MacLog.Info("startup", $"OddSnap {typeof(Program).Assembly.GetName().Version} starting.");
        // The UI library cannot start its frame timer while the display sleeps (for example a
        // closed lid with a remote session), so wait for it to wake rather than fail.
        Platform.DisplayWake.WaitUntilAwake(TimeSpan.FromMinutes(10));
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("RenderTimer", StringComparison.Ordinal))
        {
            MacLog.Error("startup", ex, "The display was not available, so OddSnap could not start. Open it again once the screen is on.");
            return 1;
        }
        finally
        {
            Instance.Dispose();
        }

        return 0;
    }

    // Also used by the Avalonia previewer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new MacOSPlatformOptions { ShowInDock = false, DisableDefaultApplicationMenuItems = true })
            .LogToTrace();
}
