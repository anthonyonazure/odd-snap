using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OddSnap.Mac.Platform;

namespace OddSnap.Mac.UI;

/// <summary>
/// A short message the person needs to see, laid out as a Mac alert: OK (or the dismiss label),
/// and optionally one other way forward as the main button.
/// </summary>
internal sealed class NoticeWindow : Window
{
    private NoticeWindow(string title, string message, string? actionLabel, Action? action, Action? closed, string? dismissLabel)
    {
        Title = "OddSnap";
        Width = 440;
        MinWidth = 360;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = Ui.AppIcon();
        Ui.CloseOnCommandW(this);

        var buttons = new List<Button>();
        if (actionLabel is not null && action is not null)
        {
            buttons.Add(Ui.Button(dismissLabel ?? "OK", Close));
            buttons.Add(Ui.Button(actionLabel, () => { action(); Close(); }, primary: true));
        }
        else
        {
            buttons.Add(Ui.Button(dismissLabel ?? "OK", Close, primary: true));
        }

        Content = Ui.Alert(title, message, buttons);
        if (closed is not null)
            Closed += (_, _) => closed();
    }

    /// <param name="closed">Runs when the window closes, after <paramref name="action"/> if that was chosen.</param>
    public static void Show(string title, string message, string? actionLabel = null, Action? action = null, Action? closed = null,
        string? dismissLabel = null) => ShowWindow(title, message, actionLabel, action, closed, dismissLabel);

    public static Window ShowWindow(string title, string message, string? actionLabel = null, Action? action = null, Action? closed = null,
        string? dismissLabel = null)
    {
        var window = new NoticeWindow(title, message, actionLabel, action, closed, dismissLabel);
        MacShell.ActivateApp();
        window.Show();
        window.Activate();
        return window;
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
        Width = 560;
        MinWidth = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = Ui.AppIcon();
        Ui.CloseOnCommandW(this);

        var steps = Ui.Caption("macOS applies the change after OddSnap reopens. Once the switch is on, choose Reopen OddSnap.");
        Content = Ui.Alert("Let OddSnap see your screen",
            "macOS asks before any app can take screenshots of other apps' windows. Open System Settings, go to Privacy & Security, then Screen & System Audio Recording, and turn on OddSnap.",
            [
                Ui.Button("Not Now", Close),
                Ui.Button("Reopen OddSnap", relaunch),
                Ui.Button("Open System Settings", permission.OpenSystemSettings, primary: true),
            ],
            steps);
    }
}

/// <summary>Version, licence and credits, centred as in a Mac About window.</summary>
internal sealed class AboutWindow : Window
{
    public AboutWindow()
    {
        Title = L.T("About OddSnap");
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = Ui.AppIcon();
        Ui.CloseOnCommandW(this);

        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "";
        var plus = version.IndexOf('+');
        if (plus > 0)
            version = version[..plus];

        TextBlock Centered(TextBlock block)
        {
            block.TextAlignment = TextAlignment.Center;
            block.HorizontalAlignment = HorizontalAlignment.Stretch;
            return block;
        }

        var name = Centered(new TextBlock { Text = "OddSnap", FontSize = 20, FontWeight = FontWeight.Bold });
        var versionText = Centered(Ui.Caption($"{L.T("Version")} {version}"));
        var description = Centered(new TextBlock
        {
            Text = L.T("A free, open source screenshot tool. The Mac version shares OddSnap's file naming, save folders and history with the Windows app."),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
        });
        var licence = Centered(Ui.Caption("Free software under the GNU General Public License, version 3 or later. It comes with no warranty."));
        var links = Ui.Row(
            Ui.Button("Source Code", () => MacShell.Open("https://github.com/jasperdevs/odd-snap")),
            Ui.Button("Licence", () => MacShell.Open("https://www.gnu.org/licenses/gpl-3.0.html")));
        links.HorizontalAlignment = HorizontalAlignment.Center;
        links.Margin = new Thickness(0, 6, 0, 0);

        Content = new StackPanel
        {
            Margin = new Thickness(28, 24, 28, 22),
            Spacing = 6,
            Children =
            {
                new Image { Source = Ui.AppIconBitmap(), Width = 72, Height = 72, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) },
                name,
                versionText,
                description,
                licence,
                links,
            },
        };
    }
}
