using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Input;
using Avalonia.Threading;
using OddSnap.Mac.Hotkeys;
using OddSnap.Mac.Platform;
using OddSnap.Mac.Services;
using OddSnap.Mac.UI;

namespace OddSnap.Mac;

/// <summary>One item in the menu bar look: an action, its translated labels and its shortcut.</summary>
internal sealed record MenuBarEntry(string Id, string Title, string Group, string? Short = null, string? Keys = null, string? Key = null, string[]? Mods = null);

internal sealed record MenuBarDelay(int Seconds, string Title);

/// <summary>Everything the helper needs to draw the menu bar look; sent whenever any of it changes.</summary>
internal sealed record MenuBarState(string Type, string Style, bool Recording, int Delay,
    IReadOnlyList<MenuBarEntry> Items, IReadOnlyList<MenuBarDelay> Delays, IReadOnlyDictionary<string, string> Labels);

/// <summary>
/// The menu bar icon. The native helper owns it for as long as OddSnap runs and draws the chosen
/// look (panel, menu or icon bar); OddSnap sends it the state and runs what is chosen. If the
/// helper is missing, or stops three times within a minute, OddSnap shows its plain menu instead,
/// so the icon never disappears.
/// </summary>
internal sealed partial class AppController
{
    private static readonly JsonSerializerOptions MenuJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private NativeJob? _menuBar;
    private readonly List<DateTime> _menuBarStops = [];
    private bool _usingPlainMenu;
    private bool _quitting;
    private readonly Dictionary<string, TaskCompletionSource<string?>> _popups = [];

    /// <summary>True while the helper draws the menu bar icon, so native popup menus are available.</summary>
    public bool NativeMenusAvailable => _menuBar is not null;

    private void StartMenuBar()
    {
        if (!_native.Available)
        {
            UsePlainMenu("the native helper is missing");
            return;
        }

        var job = _native.Start(["menubar", "--timeout", "315360000"], OnMenuBarEvent);
        _menuBar = job;
        SendMenuState();
        _ = WatchMenuBarAsync(job);
    }

    private async Task WatchMenuBarAsync(NativeJob job)
    {
        var result = await job.Completion;
        Dispatcher.UIThread.Post(() =>
        {
            if (_quitting || !ReferenceEquals(job, _menuBar))
                return;
            _menuBar = null;
            foreach (var popup in _popups.Values)
                popup.TrySetResult(null);
            _popups.Clear();
            MacLog.Warn("menubar", $"The menu bar helper stopped: {result.Error}");
            if (ShouldGiveUp(_menuBarStops, DateTime.UtcNow))
            {
                UsePlainMenu("the menu bar helper stopped three times within a minute");
                return;
            }

            DispatcherTimer.RunOnce(StartMenuBar, TimeSpan.FromSeconds(1));
        });
    }

    /// <summary>Records a stop and says whether there have been three within a minute.</summary>
    internal static bool ShouldGiveUp(List<DateTime> stops, DateTime nowUtc)
    {
        stops.RemoveAll(t => nowUtc - t > TimeSpan.FromMinutes(1));
        stops.Add(nowUtc);
        return stops.Count >= 3;
    }

    private void UsePlainMenu(string reason)
    {
        if (_usingPlainMenu)
            return;
        _usingPlainMenu = true;
        MacLog.Warn("menubar", $"Showing the plain menu because {reason}.");
        CreateTrayIcon();
    }

    private void OnMenuBarEvent(NativeResult message) => Dispatcher.UIThread.Post(() =>
    {
        switch (message.String("event"))
        {
            case "action" when message.String("id") is { } id:
                MacLog.Info("menubar", $"Action {id}.");
                RunMenuAction(id);
                break;
            case "share":
                MacLog.Info("share", message.String("error") is { Length: > 0 } shareError
                    ? $"Share failed: {shareError}"
                    : $"Share menu chose: {(message.String("service") is { Length: > 0 } service ? service : "nothing")}.");
                break;
            case "open-with":
                if (message.String("error") is { Length: > 0 } openError)
                {
                    MacLog.Warn("open-with", openError);
                    NoticeWindow.Show(L.T("Couldn't open the capture"), openError);
                }
                else
                {
                    MacLog.Info("open-with", $"Opened in: {(message.String("app") is { Length: > 0 } app ? app : "nothing chosen")}.");
                }

                break;
            case "delay" when message.Number("seconds") is { } seconds:
                var updated = _settings.Clone();
                updated.CaptureDelaySeconds = (int)seconds;
                ApplySettings(updated);
                break;
            case "popup" when message.String("token") is { } token:
                if (_popups.Remove(token, out var waiting))
                    waiting.TrySetResult(message.String("id") is { Length: > 0 } chosen ? chosen : null);
                break;
        }
    });

    internal void RunMenuAction(string id)
    {
        MacLog.Info("menubar", $"Chose {id}.");
        switch (id)
        {
            case "history": ShowHistory(); break;
            case "open-folder": OpenCapturesFolder(); break;
            case "settings": ShowSettings(); break;
            case "check-updates": _ = CheckForUpdatesAsync(userAsked: true); break;
            case "about": ShowAbout(); break;
            case "quit": Quit(); break;
            default: RunAction(id); break;
        }
    }

    private void SendMenuState() =>
        _menuBar?.Send(JsonSerializer.Serialize(BuildMenuState(_settings, _recording is not null), MenuJson));

    /// <summary>Opens the menu bar look as if its icon were clicked (--menu, for checks and pictures).</summary>
    private void OpenMenuBar() => _menuBar?.Send("""{"type":"open"}""");

    /// <summary>
    /// The capture menu shortcut: the menu bar look (Panel, Menu or Icon bar, as set) opens at the
    /// pointer, with every kind of capture and every tool.
    /// </summary>
    internal void OpenCaptureMenu()
    {
        if (_menuBar is null)
        {
            MacLog.Warn("menubar", "The capture menu needs the menu bar helper, which is not running.");
            ToastWindow.Show(L.T("Capture menu unavailable"), L.T("Use the menu bar icon, or reopen OddSnap."));
            return;
        }

        _menuBar.Send("""{"type":"open","at":"pointer"}""");
    }

    /// <summary>Closes an open panel or icon bar, for example before a capture started by a shortcut.</summary>
    private void CloseMenuBarPanel() => _menuBar?.Send("""{"type":"close"}""");

    /// <summary>
    /// Shows a native menu at the pointer and returns the chosen id, or null when nothing was
    /// chosen or native menus are unavailable (the caller then uses its own menu).
    /// </summary>
    /// <param name="anchor">Where the menu's top-left goes, in screen points from the top left; the pointer when null.</param>
    public async Task<string?> PopupMenuAsync(IReadOnlyList<(string Id, string Title)> items, Avalonia.Point? anchor = null)
    {
        if (_menuBar is null)
            return null;
        var token = Guid.NewGuid().ToString("N");
        var waiting = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _popups[token] = waiting;
        _menuBar.Send(JsonSerializer.Serialize(new
        {
            type = "popup",
            token,
            items = items.Select(i => new { id = i.Id, title = i.Title }),
            x = anchor?.X,
            y = anchor?.Y,
        }, MenuJson));
        return await waiting.Task;
    }

    internal static string StyleName(MacMenuStyle style) => style switch
    {
        MacMenuStyle.Menu => "menu",
        MacMenuStyle.IconBar => "bar",
        _ => "panel",
    };

    internal static MenuBarState BuildMenuState(MacSettings settings, bool recording)
    {
        MenuBarEntry Action(HotkeyAction action, string group, string shortTitle, string? title = null)
        {
            var combo = settings.GetHotkey(action);
            var (key, mods) = combo is null ? (null, null) : MenuKey(combo);
            return new MenuBarEntry(action.Id, title ?? L.T(action.Title), group, L.T(shortTitle), combo?.Display, key, mods);
        }

        MenuBarEntry RecordEntry()
        {
            // The Panel tile shows the short name with the shortcut under it, so the short name
            // itself says what a recording makes.
            var tile = recording ? "Stop" : settings.RecordingFormat == MacRecordingFormat.GIF ? "Record GIF" : "Record Video";
            var entry = Action(HotkeyCatalog.RecordScreen, "capture", tile, RecordTitle(settings.RecordingFormat, recording));
            // Under Record, say what it makes when no shortcut is shown there.
            return entry.Keys is null ? entry with { Keys = RecordDetail(settings.RecordingFormat) } : entry;
        }

        var items = new List<MenuBarEntry>
        {
            Action(HotkeyCatalog.CaptureArea, "capture", "Area"),
            Action(HotkeyCatalog.CaptureWindow, "capture", "Window"),
            Action(HotkeyCatalog.CaptureFullScreen, "capture", "Full Screen"),
            Action(HotkeyCatalog.ScrollingCapture, "capture", "Scrolling"),
            RecordEntry(),
            Action(HotkeyCatalog.RecognizeText, "tools", "Text"),
            Action(HotkeyCatalog.ScanCode, "tools", "QR Code"),
            Action(HotkeyCatalog.PickColor, "tools", "Color"),
            Action(HotkeyCatalog.Ruler, "tools", "Ruler"),
            Action(HotkeyCatalog.Sticker, "tools", "Sticker"),
            Action(HotkeyCatalog.Upscale, "tools", "Upscale"),
            new("history", L.T("History") + "…", "library"),
            new("open-folder", L.T("Open Captures Folder"), "library"),
            new("settings", L.T("Settings") + "…", "app", Key: ",", Mods: ["command"]),
            new("check-updates", L.T("Check for updates") + "…", "app"),
            new("about", L.T("About"), "app"),
            new("quit", L.T("Quit"), "app", Key: "q", Mods: ["command"]),
        };
        var delays = MacSettings.DelayChoices
            .Select(s => new MenuBarDelay(s, s == 0 ? L.T("No Delay") : string.Format(CultureInfo.CurrentCulture, L.T("{0} Seconds"), s)))
            .ToList();
        var labels = new Dictionary<string, string>
        {
            ["capture"] = L.T("Capture"),
            ["tools"] = L.T("Tools"),
            ["delay"] = L.T("Capture delay"),
            ["delayShort"] = L.T("Delay"),
            ["more"] = L.T("More"),
        };
        return new MenuBarState("state", StyleName(settings.MenuStyle), recording, settings.CaptureDelaySeconds, items, delays, labels);
    }

    /// <summary>The key and modifiers a native menu shows for a shortcut; letters and digits only.</summary>
    internal static (string? Key, string[]? Mods) MenuKey(HotkeyCombo combo)
    {
        var gesture = ToGesture(combo);
        string? key = gesture?.Key switch
        {
            >= Key.D0 and <= Key.D9 => ((char)('0' + (gesture.Key - Key.D0))).ToString(),
            >= Key.A and <= Key.Z => ((char)('a' + (gesture.Key - Key.A))).ToString(),
            _ => null,
        };
        if (key is null)
            return (null, null);
        var mods = new List<string>();
        if (combo.Modifiers.HasFlag(HotkeyModifiers.Control)) mods.Add("control");
        if (combo.Modifiers.HasFlag(HotkeyModifiers.Option)) mods.Add("option");
        if (combo.Modifiers.HasFlag(HotkeyModifiers.Shift)) mods.Add("shift");
        if (combo.Modifiers.HasFlag(HotkeyModifiers.Command)) mods.Add("command");
        return (key, mods.ToArray());
    }
}
