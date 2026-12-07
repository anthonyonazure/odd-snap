using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OddSnap.Mac.Platform;

namespace OddSnap.Mac.UI;

/// <summary>A short message the person needs to see: OK, and optionally one other way forward.</summary>
internal sealed class NoticeWindow : Window
{
    private NoticeWindow(string title, string message, string? actionLabel, Action? action, Action? closed, string? dismissLabel)
    {
        Title = "OddSnap";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = Ui.AppIcon();
        var buttons = actionLabel is not null && action is not null
            ? Ui.Row(Ui.Button(dismissLabel ?? "OK", Close), Ui.Button(actionLabel, () => { action(); Close(); }, primary: true))
            : Ui.Row(Ui.Button(dismissLabel ?? "OK", Close, primary: true));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 10,
            Children = { Ui.Title(title), Ui.Text(message), buttons },
        };
        if (closed is not null)
            Closed += (_, _) => closed();
    }

    /// <param name="closed">Runs when the window closes, after <paramref name="action"/> if that was chosen.</param>
    public static void Show(string title, string message, string? actionLabel = null, Action? action = null, Action? closed = null,
        string? dismissLabel = null)
    {
        var window = new NoticeWindow(title, message, actionLabel, action, closed, dismissLabel);
        MacShell.ActivateApp();
        window.Show();
        window.Activate();
    }
}

/// <summary>
/// Explains the Screen Recording switch. macOS applies a new grant only after the app reopens,
/// so the window offers System Settings first and then a one-click reopen.
/// </summary>
internal sealed class PermissionWindow : Window
{
    public PermissionWindow(IScreenRecordingPermission permission, Action relaunch)
    {
        Title = L.T("OddSnap needs Screen Recording");
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = Ui.AppIcon();

        var buttons = Ui.Row(
            Ui.Button("Not now", Close),
            Ui.Button("Reopen OddSnap", relaunch),
            Ui.Button("Open System Settings", permission.OpenSystemSettings, primary: true));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 10,
            Children =
            {
                Ui.Title("Let OddSnap see your screen"),
                Ui.Text("macOS asks before any app can take screenshots of other apps' windows. " +
                        "Open System Settings, go to Privacy & Security, then Screen & System Audio Recording, " +
                        "and turn on OddSnap."),
                Ui.Caption("macOS applies the change after OddSnap reopens. Once the switch is on, choose Reopen OddSnap."),
                buttons,
            },
        };
    }
}

/// <summary>Version, licence and credits.</summary>
internal sealed class AboutWindow : Window
{
    public AboutWindow()
    {
        Title = L.T("About OddSnap");
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = Ui.AppIcon();

        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "";
        var plus = version.IndexOf('+');
        if (plus > 0)
            version = version[..plus];

        var logo = new Image
        {
            Source = new Avalonia.Media.Imaging.Bitmap(Avalonia.Platform.AssetLoader.Open(new Uri("avares://OddSnap/Assets/oddsnap.png"))),
            Width = 64,
            Height = 64,
            HorizontalAlignment = HorizontalAlignment.Left,
        };

        var source = Ui.Button("Source Code", () => MacShell.Open("https://github.com/jasperdevs/odd-snap"));
        var license = Ui.Button("Licence", () => MacShell.Open("https://www.gnu.org/licenses/gpl-3.0.html"));

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children =
            {
                logo,
                Ui.Title("OddSnap for Mac"),
                Ui.Caption($"Version {version}"),
                Ui.Text("A free, open source screenshot tool. The Mac version shares OddSnap's file naming, " +
                        "save folders and history database with the Windows app."),
                Ui.Caption("OddSnap is free software under the GNU General Public License, version 3 or later. " +
                           "It comes with no warranty."),
                Ui.Row(source, license),
            },
        };
    }
}
