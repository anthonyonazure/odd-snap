using System.Windows;
using System.Windows.Controls;
using OddSnap.Services.Destinations;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MenuItem = System.Windows.Controls.MenuItem;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBox = System.Windows.Controls.TextBox;

namespace OddSnap.UI;

/// <summary>
/// "Cloud destinations" at the top of Settings, Uploads, Images: one card per connection (with
/// Edit) and an Add menu listing every kind. Built in code from the shared catalog, so the
/// upstream settings layout is unchanged apart from where this section is inserted.
/// </summary>
public partial class SettingsWindow
{
    private StackPanel? _cloudSection;

    private void EnsureCloudDestinationsSection()
    {
        if (_cloudSection is null)
        {
            _cloudSection = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            ImageUploadsPanel.Children.Insert(0, _cloudSection);
            // The page scrolls sideways, so long descriptions would never wrap; keep the section as wide as the view.
            void Fit() => _cloudSection.MaxWidth = Math.Max(320, UploadsPanel.ViewportWidth);
            UploadsPanel.SizeChanged += (_, _) => Fit();
            UploadsPanel.ScrollChanged += (_, _) => Fit();
            Fit();
            App.CloudConnectionsChanged += OnCloudConnectionsChanged;
            Closed += (_, _) => App.CloudConnectionsChanged -= OnCloudConnectionsChanged;
        }

        RebuildCloudDestinationsSection();
    }

    private void OnCloudConnectionsChanged() => Dispatcher.BeginInvoke(RebuildCloudDestinationsSection);

    private void RebuildCloudDestinationsSection()
    {
        if (_cloudSection is null)
            return;
        _cloudSection.Children.Clear();
        _cloudSection.Children.Add(new TextBlock { Text = Services.LocalizationService.Translate("Cloud destinations"), Style = (Style)FindResource("SectionLabel") });

        foreach (var connection in App.CloudConnections)
        {
            var info = DestinationCatalog.Info(connection.Kind);
            var parts = new List<string> { info.MenuLabel };
            if (!string.IsNullOrWhiteSpace(connection.Account))
                parts.Add(connection.Account!);
            if (connection.Automatic)
                parts.Add(Services.LocalizationService.Translate("every capture"));
            if (App.CloudUploader.Missing(connection) is { } missing)
                parts.Add(Services.LocalizationService.Translate("not ready") + ": " + missing);
            var target = connection;
            var edit = new Button { Content = Services.LocalizationService.Translate("Edit…"), MinWidth = 80 };
            System.Windows.Automation.AutomationProperties.SetName(edit, "Edit " + connection.DisplayName);
            edit.Click += (_, _) => OpenCloudDestinationEditor(target, isNew: false);
            _cloudSection.Children.Add(CloudRow("", connection.DisplayName, string.Join(" · ", parts), edit));
        }

        var add = new Button { Content = Services.LocalizationService.Translate("Add…"), MinWidth = 80 };
        System.Windows.Automation.AutomationProperties.SetName(add, "Add a cloud destination");
        add.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = add, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var info in DestinationCatalog.Offered)
            {
                var item = new MenuItem { Header = info.MenuLabel };
                var kind = info.Kind;
                item.Click += (_, _) => OpenCloudDestinationEditor(DestinationCatalog.NewConnection(kind), isNew: true);
                menu.Items.Add(item);
            }

            menu.IsOpen = true;
        };
        _cloudSection.Children.Add(CloudRow("",
            App.CloudConnections.Count == 0 ? "Add a cloud destination" : "Add another",
            "OneDrive (personal or work), SharePoint, Google Drive, Dropbox, Box, Azure Blob, S3 and compatible, Google Cloud Storage, WebDAV, SFTP or a synced folder. Add as many as you like; the preview's cloud button offers them all.",
            add));
    }

    private Border CloudRow(string glyph, string title, string description, FrameworkElement accessory)
    {
        var grid = new Grid { Style = (Style)FindResource("SettingRow") };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new Border { Style = (Style)FindResource("SettingIconFrame"), Child = new TextBlock { Text = glyph, Style = (Style)FindResource("SettingIconGlyph") } });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = Services.LocalizationService.Translate(title), Style = (Style)FindResource("SettingTitle"), TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = Services.LocalizationService.Translate(description), Style = (Style)FindResource("SettingDescription"), TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        accessory.VerticalAlignment = VerticalAlignment.Center;
        accessory.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(accessory, 2);
        grid.Children.Add(accessory);
        return new Border { Style = (Style)FindResource("SettingCard"), Child = grid };
    }

    private void OpenCloudDestinationEditor(DestinationConnection connection, bool isNew)
    {
        var editor = new CloudDestinationEditorWindow(connection, isNew) { Owner = this };
        editor.ShowDialog();
    }
}
