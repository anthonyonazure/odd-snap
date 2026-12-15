using Avalonia.Controls;
using OddSnap.Mac.Services;
using OddSnap.Services.Destinations;

namespace OddSnap.Mac.UI;

/// <summary>The Cloud destinations list on the Uploads page: each connection with Edit, and Add for a new one.</summary>
internal sealed partial class SettingsWindow
{
    private Control CloudDestinationsGroup()
    {
        var rows = new List<Control?>();
        foreach (var connection in _controller.Connections)
        {
            var info = DestinationCatalog.Info(connection.Kind);
            var parts = new List<string> { info.MenuLabel };
            if (!string.IsNullOrWhiteSpace(connection.Account))
                parts.Add(connection.Account!);
            if (connection.Automatic)
                parts.Add(L.T("every capture"));
            if (_controller.Destinations.Missing(connection) is { } missing)
                parts.Add(L.T("not ready") + ": " + missing);
            var edit = Ui.Button(L.T("Edit…"), () => OpenDestinationEditor(connection, isNew: false));
            Avalonia.Automation.AutomationProperties.SetName(edit, string.Format(L.T("Edit {0}"), connection.DisplayName));
            rows.Add(Ui.SettingRow(connection.DisplayName, string.Join(" · ", parts), edit));
        }

        var add = Ui.Button(L.T("Add…"), () => { });
        Avalonia.Automation.AutomationProperties.SetName(add, "Add a cloud destination");
        var menu = new MenuFlyout();
        foreach (var info in DestinationCatalog.Offered)
        {
            var item = new MenuItem { Header = info.MenuLabel };
            item.Click += (_, _) => OpenDestinationEditor(DestinationCatalog.NewConnection(info.Kind), isNew: true);
            menu.Items.Add(item);
        }

        add.Click += (_, _) => menu.ShowAt(add);
        rows.Add(Ui.SettingRow(_controller.Connections.Count == 0 ? L.T("No cloud destinations yet") : L.T("Add another"),
            L.T("OneDrive, SharePoint, Google Drive, Dropbox, Box, Azure, S3, Google Cloud, WebDAV, SFTP or a synced folder."), add));
        return Ui.Group(L.T("Cloud destinations"),
            L.T("Send captures to your own storage. Add as many as you like, even two accounts of the same kind; each can copy a shareable link, a private link or nothing. The card's Upload button offers them all."),
            rows);
    }

    private void OpenDestinationEditor(DestinationConnection connection, bool isNew)
    {
        var editor = new DestinationEditorWindow(_controller, connection, isNew);
        editor.Saved += Rebuild;
        editor.Show(this);
    }
}
