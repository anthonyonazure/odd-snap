using System.Text.Json;
using OddSnap.Mac.Services;
using Xunit;

namespace OddSnap.Mac.Tests;

public sealed class MenuBarTests
{
    [Fact]
    public void ThePanelIsTheDefaultLook()
    {
        var settings = new MacSettings();
        Assert.Equal(MacMenuStyle.Panel, settings.MenuStyle);
        Assert.Equal("panel", AppController.BuildMenuState(settings, recording: false).Style);
        Assert.Equal("menu", AppController.StyleName(MacMenuStyle.Menu));
        Assert.Equal("bar", AppController.StyleName(MacMenuStyle.IconBar));
    }

    [Fact]
    public void AnUnknownLookFallsBackToThePanel()
    {
        using var home = new TempHome();
        var settings = new MacSettings { MenuStyle = (MacMenuStyle)42 };
        settings.Normalize(home.Paths);
        Assert.Equal(MacMenuStyle.Panel, settings.MenuStyle);
    }

    [Fact]
    public void TheStateCarriesEveryActionWithItsShortcut()
    {
        var state = AppController.BuildMenuState(new MacSettings(), recording: false);
        Assert.Equal(["capture-area", "capture-window", "capture-full-screen", "capture-scrolling", "record-screen"],
            state.Items.Where(i => i.Group == "capture").Select(i => i.Id));
        Assert.Equal(6, state.Items.Count(i => i.Group == "tools"));
        Assert.Contains(state.Items, i => i.Id == "quit" && i.Group == "app" && i.Key == "q");
        var area = state.Items.Single(i => i.Id == "capture-area");
        Assert.Equal("⌃⌥4", area.Keys);
        Assert.Equal("4", area.Key);
        Assert.Equal(["control", "option"], area.Mods!);
        Assert.Null(state.Items.Single(i => i.Id == "sticker").Keys);
        Assert.Equal([0, 3, 5, 10], state.Delays.Select(d => d.Seconds));
    }

    [Fact]
    public void RecordBecomesStopWhileRecording()
    {
        var idle = AppController.BuildMenuState(new MacSettings(), recording: false).Items.Single(i => i.Id == "record-screen");
        var busy = AppController.BuildMenuState(new MacSettings(), recording: true).Items.Single(i => i.Id == "record-screen");
        Assert.NotEqual(idle.Title, busy.Title);
        Assert.Contains("Stop", busy.Title, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheStateIsOneLineOfCamelCaseJson()
    {
        var state = AppController.BuildMenuState(new MacSettings { CaptureDelaySeconds = 5 }, recording: false);
        var json = JsonSerializer.Serialize(state, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        });
        Assert.DoesNotContain('\n', json);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("state", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(5, doc.RootElement.GetProperty("delay").GetInt32());
        Assert.Equal("capture-area", doc.RootElement.GetProperty("items")[0].GetProperty("id").GetString());
    }

    [Fact]
    public void ThreeStopsInAMinuteMeanThePlainMenu()
    {
        var stops = new List<DateTime>();
        var start = new DateTime(2026, 12, 7, 3, 0, 0, DateTimeKind.Utc);
        Assert.False(AppController.ShouldGiveUp(stops, start));
        Assert.False(AppController.ShouldGiveUp(stops, start.AddSeconds(30)));
        Assert.True(AppController.ShouldGiveUp(stops, start.AddSeconds(50)));

        var spread = new List<DateTime>();
        Assert.False(AppController.ShouldGiveUp(spread, start));
        Assert.False(AppController.ShouldGiveUp(spread, start.AddSeconds(70)));
        Assert.False(AppController.ShouldGiveUp(spread, start.AddSeconds(140)));
    }

    [Fact]
    public void TheMenuAndTheCardsMoreMenuCanBeOpenedFromTheCommandLine()
    {
        Assert.Equal(LaunchAction.OpenMenu, LaunchCommand.Parse(["--menu"]).Action);
        var card = LaunchCommand.Parse(["--card", "/tmp/a.png", "--more"]);
        Assert.Equal(LaunchAction.Card, card.Action);
        Assert.True(card.OpenMore);
        Assert.False(LaunchCommand.Parse(["--card", "/tmp/a.png"]).OpenMore);
    }

    [Fact]
    public void AccessibilityToolsCanPickADropDownItemByName()
    {
        object?[] items = ["Panel", "Menu", "Icon bar"];
        Assert.Equal(2, OddSnap.Mac.UI.MacComboBox.IndexOf(items, "icon bar"));
        Assert.Equal(0, OddSnap.Mac.UI.MacComboBox.IndexOf(items, " Panel "));
        Assert.Equal(-1, OddSnap.Mac.UI.MacComboBox.IndexOf(items, "Ribbon"));
    }
}
