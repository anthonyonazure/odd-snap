using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace OddSnap.Mac;

public sealed partial class App : Application
{
    private AppController? _controller;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // A menu bar app should survive one failed click: log the error and keep running.
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            MacLog.Error("ui", e.Exception, "A window action failed.");
            e.Handled = true;
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _controller = new AppController(this, desktop, Program.Paths);
            _controller.Start(Program.InitialCommand, Program.Instance);
            desktop.Exit += (_, _) => _controller.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
