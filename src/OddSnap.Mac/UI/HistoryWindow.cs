using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using OddSnap.Mac.Platform;
using OddSnap.Services;

namespace OddSnap.Mac.UI;

/// <summary>Which captures the History window lists.</summary>
internal enum HistoryFilter
{
    All,
    Screenshots,
    Recordings,
    Stickers,
}

/// <summary>One capture or recording in the history grid. Its thumbnail is made in the background.</summary>
internal sealed class HistoryItem
{
    public HistoryItem(HistoryEntry entry) => Entry = entry;

    public HistoryEntry Entry { get; }
    public Bitmap? Thumbnail { get; private set; }
    public double Seconds { get; private set; }
    public bool IsRecording => AppController.IsRecordingEntry(Entry);

    /// <summary>What screen readers announce for the tile.</summary>
    public override string ToString() => $"{(IsRecording ? "Recording" : "Capture")} {Entry.FileName}, {Entry.CapturedAt:g}";

    public event Action? ThumbnailReady;

    public async Task LoadThumbnailAsync(AppController controller)
    {
        try
        {
            var source = Entry.FilePath;
            if (Entry.Kind == HistoryKind.Video)
            {
                var (path, seconds) = await controller.RecordingThumbnailAsync(Entry.FilePath);
                Seconds = seconds;
                if (path is null)
                    return;
                source = path;
            }

            var bitmap = await Task.Run(() =>
            {
                using var stream = File.OpenRead(source);
                return Bitmap.DecodeToWidth(stream, 400, BitmapInterpolationMode.MediumQuality);
            });
            Thumbnail = bitmap;
            Dispatcher.UIThread.Post(() => ThumbnailReady?.Invoke());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            // A file that cannot be read keeps its placeholder.
        }
    }
}

/// <summary>Past captures and recordings, newest first, from the shared history database.</summary>
internal sealed class HistoryWindow : Window
{
    private const int MaxShown = 300;
    private const double TileWidth = 196;
    private const double ThumbHeight = 124;

    private readonly AppController _controller;
    private readonly ListBox _list;
    private readonly TextBlock _summary;
    private readonly WrapPanel _actions;
    private readonly Control _empty;
    private readonly List<ToggleButton> _segments = [];
    private HistoryFilter _filter = HistoryFilter.All;

    public HistoryWindow(AppController controller)
    {
        _controller = controller;
        Title = L.T("OddSnap History");
        Icon = Ui.AppIcon();
        Width = 900;
        Height = 640;
        MinWidth = 560;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Ui.CloseOnCommandW(this);

        // Toolbar: what to show, how many, and the folder.
        var segments = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var (filter, label) in new[] { (HistoryFilter.All, "All"), (HistoryFilter.Screenshots, "Screenshots"), (HistoryFilter.Recordings, "Recordings"), (HistoryFilter.Stickers, "Stickers") })
        {
            var segment = new ToggleButton { Content = L.T(label), IsChecked = filter == _filter, Padding = new Thickness(10, 2), MinHeight = 22, CornerRadius = new CornerRadius(5) };
            Avalonia.Automation.AutomationProperties.SetName(segment, $"Show {label}");
            segment.Click += (_, _) =>
            {
                _filter = filter;
                foreach (var other in _segments)
                    other.IsChecked = ReferenceEquals(other, segment);
                Reload();
            };
            _segments.Add(segment);
            segments.Children.Add(segment);
        }

        var segmentBox = Ui.Themed(new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(2), Child = segments, VerticalAlignment = VerticalAlignment.Center }, Border.BackgroundProperty, "OsSelectedBrush");
        _summary = Ui.Caption("");
        _summary.TextWrapping = TextWrapping.NoWrap;
        _summary.TextTrimming = TextTrimming.CharacterEllipsis;
        _summary.VerticalAlignment = VerticalAlignment.Center;
        _summary.Margin = new Thickness(12, 0);
        var openFolder = Ui.Button("Open Folder", _controller.OpenCapturesFolder);
        var toolbar = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(segmentBox, Dock.Left);
        DockPanel.SetDock(openFolder, Dock.Right);
        toolbar.Children.Add(segmentBox);
        toolbar.Children.Add(openFolder);
        toolbar.Children.Add(_summary);
        var top = Ui.Themed(new Border { Padding = new Thickness(16, 10), BorderThickness = new Thickness(0, 0, 0, 0.5), Child = toolbar }, Border.BorderBrushProperty, "OsSeparatorBrush");

        _list = new ListBox
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal }),
            ItemTemplate = new FuncDataTemplate<HistoryItem>((item, _) => BuildTile(item), supportsRecycling: false),
            Background = Brushes.Transparent,
            Padding = new Thickness(10),
            ClipToBounds = true,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(ListBoxItem.PaddingProperty, new Thickness(6)),
                new Setter(ListBoxItem.MarginProperty, new Thickness(3)),
                new Setter(ListBoxItem.CornerRadiusProperty, new CornerRadius(10)),
            },
        });
        _list.SelectionChanged += (_, _) => UpdateActions();
        _list.DoubleTapped += (_, _) => WithSelected(OpenEntry);
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Back && e.KeyModifiers.HasFlag(KeyModifiers.Meta))
                WithSelected(MoveToTrash);
            else if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Meta))
                WithSelected(CopyEntry);
            else if (e.Key == Key.Enter)
                WithSelected(OpenEntry);
        };

        var emptyText = new TextBlock { Text = "", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 340 };
        emptyText.Classes.Add("caption");
        emptyText.FontSize = 13;
        _empty = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Children = { Ui.Symbol(controller.SymbolPath("photo"), 40, "OsSecondaryTextBrush"), emptyText },
        };
        _emptyText = emptyText;

        _actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 8 };
        var bottom = Ui.Themed(new Border { Padding = new Thickness(16, 10), BorderThickness = new Thickness(0, 0.5, 0, 0), Child = _actions }, Border.BorderBrushProperty, "OsSeparatorBrush");
        Ui.Themed(bottom, Border.BackgroundProperty, "OsWindowBrush");

        var middle = new Grid { Children = { _list, _empty } };
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(middle);
        Content = root;

        _controller.History.Changed += OnHistoryChanged;
        Closed += (_, _) => _controller.History.Changed -= OnHistoryChanged;
        Reload();
    }

    private readonly TextBlock _emptyText;

    /// <summary>The entries a filter shows: screenshots, stickers and recordings (videos and GIFs).</summary>
    internal static List<HistoryEntry> Shown(IEnumerable<HistoryEntry> entries, HistoryFilter filter) =>
        entries.Where(e => filter switch
        {
            HistoryFilter.Screenshots => e.Kind == HistoryKind.Image,
            HistoryFilter.Recordings => e.Kind is HistoryKind.Video or HistoryKind.Gif,
            HistoryFilter.Stickers => e.Kind == HistoryKind.Sticker,
            _ => e.Kind is HistoryKind.Image or HistoryKind.Sticker or HistoryKind.Video or HistoryKind.Gif,
        }).Take(MaxShown).ToList();

    private void OnHistoryChanged() => Dispatcher.UIThread.Post(Reload);

    private void Reload()
    {
        var entries = Shown(_controller.History.Entries, _filter);
        var items = entries.Select(e => new HistoryItem(e)).ToList();
        _list.ItemsSource = items;
        var noun = _filter switch
        {
            HistoryFilter.Recordings => ("recording", "recordings"),
            HistoryFilter.Stickers => ("sticker", "stickers"),
            HistoryFilter.Screenshots => ("screenshot", "screenshots"),
            _ => ("item", "items"),
        };
        _summary.Text = entries.Count == 0 ? "" : $"{entries.Count} {(entries.Count == 1 ? noun.Item1 : noun.Item2)}" + (entries.Count == MaxShown ? ", newest shown" : "");
        _empty.IsVisible = entries.Count == 0;
        _emptyText.Text = _filter == HistoryFilter.Recordings
            ? "No recordings yet. Choose Record from the menu bar icon."
            : "Nothing here yet. Take a capture from the menu bar icon or with a shortcut.";
        UpdateActions();
        _ = LoadThumbnailsAsync(items);
    }

    private async Task LoadThumbnailsAsync(IReadOnlyList<HistoryItem> items)
    {
        foreach (var item in items)
        {
            if (!ReferenceEquals(_list.ItemsSource, items))
                return;
            await item.LoadThumbnailAsync(_controller);
        }
    }

    private Control BuildTile(HistoryItem item)
    {
        var image = new Image { Stretch = Stretch.Uniform, Source = item.Thumbnail };
        var badge = new Border
        {
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromArgb(165, 0, 0, 0)),
            Padding = new Thickness(6, 2),
            Margin = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsVisible = item.IsRecording,
            Child = new TextBlock { Text = RecordingBadge(item), FontSize = 10, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White },
        };
        var play = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(17),
            Background = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = item.IsRecording,
            Child = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0), Child = Ui.Symbol(_controller.SymbolPath("play"), 13, fixedBrush: Brushes.White) },
        };
        item.ThumbnailReady += () =>
        {
            image.Source = item.Thumbnail;
            if (badge.Child is TextBlock text)
                text.Text = RecordingBadge(item);
        };
        var thumb = Ui.Themed(new Border
        {
            Width = TileWidth,
            Height = ThumbHeight,
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Child = new Grid { Children = { image, play, badge } },
        }, Border.BackgroundProperty, "OsCanvasBrush");

        var name = new TextBlock { Text = item.Entry.FileName, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = TileWidth, Margin = new Thickness(2, 6, 2, 0) };
        var uploaded = string.IsNullOrWhiteSpace(item.Entry.UploadProvider) || string.IsNullOrWhiteSpace(item.Entry.UploadUrl) ? "" : $" · {item.Entry.UploadProvider}";
        var detail = Ui.Caption($"{item.Entry.CapturedAt:g} · {item.Entry.Width} × {item.Entry.Height}{uploaded}");
        detail.TextWrapping = TextWrapping.NoWrap;
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        detail.MaxWidth = TileWidth;
        detail.Margin = new Thickness(2, 1, 2, 0);
        ToolTip.SetTip(name, item.Entry.FilePath);
        return new StackPanel { Width = TileWidth, Children = { thumb, name, detail } };
    }

    private static string RecordingBadge(HistoryItem item)
    {
        if (item.Entry.Kind == HistoryKind.Gif)
            return "GIF";
        return item.Seconds > 0 ? $"MP4 · {AppController.FormatDuration(item.Seconds)}" : "MP4";
    }

    /// <summary>The buttons for what is selected: a screenshot can be edited, a video played or turned into a GIF.</summary>
    private void UpdateActions()
    {
        _actions.Children.Clear();
        if (_list.SelectedItem is not HistoryItem item)
        {
            _actions.Children.Add(new TextBlock { Text = L.T("Select an item to copy, open or share it."), Classes = { "caption" }, VerticalAlignment = VerticalAlignment.Center });
            return;
        }

        var entry = item.Entry;
        void Add(string text, Action<HistoryEntry> run, bool primary = false) => _actions.Children.Add(Ui.Button(text, () => run(entry), primary));
        switch (entry.Kind)
        {
            case HistoryKind.Video:
                Add("Move to Trash", MoveToTrash);
                Add("Show in Finder", e => MacShell.RevealInFinder(e.FilePath));
                Add("Copy", CopyEntry);
                Add("Save as GIF", e => _ = SaveAsGifAsync(e));
                Add("Play", OpenEntry, primary: true);
                break;
            case HistoryKind.Gif:
                Add("Move to Trash", MoveToTrash);
                Add("Show in Finder", e => MacShell.RevealInFinder(e.FilePath));
                Add("Copy", CopyEntry);
                Add("Open", OpenEntry, primary: true);
                break;
            default:
                Add("Move to Trash", MoveToTrash);
                Add("Show in Finder", e => MacShell.RevealInFinder(e.FilePath));
                if (!string.IsNullOrWhiteSpace(entry.UploadUrl))
                    Add("Copy Link", e => _summary.Text = new MacPasteboard().WriteText(e.UploadUrl!) ? "Link copied." : "The clipboard refused the link.");
                Add("Edit", OpenEntry);
                Add("Copy", CopyEntry, primary: true);
                break;
        }
    }

    private void OpenEntry(HistoryEntry entry)
    {
        if (AppController.IsRecordingEntry(entry))
            _controller.PlayRecording(entry.FilePath);
        else
            _controller.OpenFileInEditor(entry.FilePath);
    }

    private async Task SaveAsGifAsync(HistoryEntry entry)
    {
        _summary.Text = L.T("Making the GIF…");
        var gif = await _controller.SaveRecordingAsGifAsync(entry.FilePath);
        _summary.Text = gif is null ? L.T("No GIF was made. The video is unchanged.") : $"{L.T("Saved")} {Path.GetFileName(gif)}.";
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

    /// <summary>A screenshot is copied as a picture; a recording is copied as the file itself.</summary>
    private void CopyEntry(HistoryEntry entry)
    {
        if (AppController.IsRecordingEntry(entry))
        {
            _summary.Text = _controller.CopyFile(entry.FilePath) ? $"Copied {entry.FileName}, ready to paste." : "The clipboard refused the file.";
            return;
        }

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
