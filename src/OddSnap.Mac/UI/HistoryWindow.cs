using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OddSnap.Mac.Platform;
using OddSnap.Services;

namespace OddSnap.Mac.UI;

/// <summary>One capture in the history grid. Its thumbnail is decoded in the background.</summary>
internal sealed class HistoryItem
{
    public HistoryItem(HistoryEntry entry) => Entry = entry;

    public HistoryEntry Entry { get; }
    public Bitmap? Thumbnail { get; private set; }

    /// <summary>What screen readers announce for the tile.</summary>
    public override string ToString() => $"{Entry.FileName}, captured {Entry.CapturedAt:g}";
    public event Action? ThumbnailReady;

    public void LoadThumbnail()
    {
        try
        {
            using var stream = File.OpenRead(Entry.FilePath);
            Thumbnail = Bitmap.DecodeToWidth(stream, 220, BitmapInterpolationMode.MediumQuality);
            Dispatcher.UIThread.Post(() => ThumbnailReady?.Invoke());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // A file that cannot be read keeps its placeholder.
        }
    }
}

/// <summary>Past captures, newest first, from the shared history database.</summary>
internal sealed class HistoryWindow : Window
{
    private const int MaxShown = 300;

    private readonly AppController _controller;
    private readonly ListBox _list;
    private readonly TextBlock _summary;
    private readonly StackPanel _selectionActions;
    private readonly Button _copyLink;

    public HistoryWindow(AppController controller)
    {
        _controller = controller;
        Title = L.T("OddSnap History");
        Icon = Ui.AppIcon();
        Width = 860;
        Height = 600;
        MinWidth = 520;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _summary = Ui.Caption("");
        _summary.VerticalAlignment = VerticalAlignment.Center;

        _copyLink = Ui.Button("Copy link", () => WithSelected(e =>
        {
            if (!string.IsNullOrWhiteSpace(e.UploadUrl))
                _summary.Text = new MacPasteboard().WriteText(e.UploadUrl) ? "Link copied." : "The clipboard refused the link.";
        }));
        _selectionActions = Ui.Row(
            Ui.Button("Copy", () => WithSelected(CopyEntry)),
            _copyLink,
            Ui.Button("Edit", () => WithSelected(e => _controller.OpenFileInEditor(e.FilePath))),
            Ui.Button("Show in Finder", () => WithSelected(e => MacShell.RevealInFinder(e.FilePath))),
            Ui.Button("Move to Trash", () => WithSelected(MoveToTrash)));

        var openFolder = Ui.Button("Open Folder", _controller.OpenCapturesFolder);
        var top = new DockPanel { Margin = new Thickness(12, 10), LastChildFill = false };
        DockPanel.SetDock(_summary, Dock.Left);
        DockPanel.SetDock(openFolder, Dock.Right);
        top.Children.Add(_summary);
        top.Children.Add(openFolder);

        _selectionActions.Margin = new Thickness(12, 0, 12, 10);

        _list = new ListBox
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal }),
            ItemTemplate = new FuncDataTemplate<HistoryItem>((item, _) => BuildTile(item), supportsRecycling: false),
            Background = Brushes.Transparent,
            Padding = new Thickness(8),
        };
        _list.SelectionChanged += (_, _) => UpdateSelectionState();
        _list.DoubleTapped += (_, _) => WithSelected(e => _controller.OpenFileInEditor(e.FilePath));
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Back && e.KeyModifiers.HasFlag(KeyModifiers.Meta))
                WithSelected(MoveToTrash);
            else if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Meta))
                WithSelected(CopyEntry);
        };

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_selectionActions, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(_selectionActions);
        root.Children.Add(_list);
        Content = root;

        _controller.History.Changed += OnHistoryChanged;
        Closed += (_, _) => _controller.History.Changed -= OnHistoryChanged;
        Reload();
    }

    private void OnHistoryChanged() => Dispatcher.UIThread.Post(Reload);

    private void Reload()
    {
        var entries = _controller.History.Entries
            .Where(e => e.Kind is HistoryKind.Image or HistoryKind.Sticker)
            .Take(MaxShown)
            .ToList();
        var items = entries.Select(e => new HistoryItem(e)).ToList();
        _list.ItemsSource = items;
        _summary.Text = entries.Count == 0
            ? "No captures yet. Take one from the menu bar or with a shortcut."
            : $"{entries.Count} capture{(entries.Count == 1 ? "" : "s")}" + (entries.Count == MaxShown ? " (newest shown)" : "");
        UpdateSelectionState();
        _ = Task.Run(() =>
        {
            foreach (var item in items)
                item.LoadThumbnail();
        });
    }

    private static Control BuildTile(HistoryItem item)
    {
        var image = new Image { Width = 200, Height = 124, Stretch = Stretch.Uniform, Source = item.Thumbnail };
        item.ThumbnailReady += () => image.Source = item.Thumbnail;
        var name = new TextBlock
        {
            Text = item.Entry.FileName,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 200,
        };
        var uploaded = string.IsNullOrWhiteSpace(item.Entry.UploadProvider) || string.IsNullOrWhiteSpace(item.Entry.UploadUrl)
            ? ""
            : $" · {item.Entry.UploadProvider}";
        var detail = Ui.Caption($"{item.Entry.CapturedAt:g} · {item.Entry.Width} × {item.Entry.Height}{uploaded}");
        detail.MaxWidth = 200;
        ToolTip.SetTip(name, item.Entry.FilePath);
        return new StackPanel { Width = 208, Margin = new Thickness(4), Spacing = 3, Children = { image, name, detail } };
    }

    private void UpdateSelectionState()
    {
        _selectionActions.IsEnabled = _list.SelectedItem is HistoryItem;
        _copyLink.IsVisible = _list.SelectedItem is HistoryItem { Entry.UploadUrl: { Length: > 0 } };
    }

    private void MoveToTrash(HistoryEntry entry)
    {
        if (!_controller.History.Remove(entry, deleteFile: true))
            NoticeWindow.Show("Couldn't move to the Trash", $"macOS wouldn't move {Path.GetFileName(entry.FilePath)} to the Trash, so it is still on disk and still in history.");
    }

    private void WithSelected(Action<HistoryEntry> action)
    {
        if (_list.SelectedItem is HistoryItem item)
            action(item.Entry);
    }

    private void CopyEntry(HistoryEntry entry)
    {
        try
        {
            var bytes = File.ReadAllBytes(entry.FilePath);
            if (!entry.FilePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                bytes = Services.ImageFiles.ToPng(bytes);
            _summary.Text = _controller.CopyToClipboard(bytes) ? $"Copied {entry.FileName}." : "The clipboard refused the image.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _summary.Text = "That capture couldn't be read.";
        }
    }
}
