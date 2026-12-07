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
        InitialCommand = LaunchCommand.Parse(args);

        Instance = new SingleInstance(Paths.SocketPath);
        if (Instance.TryForward(args))
        {
            MacLog.Info("startup", "OddSnap is already running; handed the request to it.");
            return 0;
        }

        MacLog.Info("startup", $"OddSnap {typeof(Program).Assembly.GetName().Version} starting.");
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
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
