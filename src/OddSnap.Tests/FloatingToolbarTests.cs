using System.Drawing;
using System.Text.Json;
using OddSnap.Helpers;
using OddSnap.Models;
using OddSnap.Services;
using OddSnap.UI;
using Xunit;

namespace OddSnap.Tests;

public sealed class FloatingToolbarGeometryTests
{
    private static readonly FloatingToolbarSizing Defaults = FloatingToolbarSizing.From(new FloatingToolbarSettings());

    [Fact]
    public void HorizontalStrip_LaysButtonsInOneRowAfterTheGrip()
    {
        var layout = FloatingToolbarGeometry.Compute(FloatingToolbarLayout.Horizontal, 8, Defaults);

        // 6 padding + 16 grip + 4 gap + 8 x 40 buttons + 7 x 4 gaps + 6 padding.
        Assert.Equal(380, layout.Width);
        Assert.Equal(52, layout.Height);
        Assert.Equal(8, layout.Buttons.Count);
        Assert.All(layout.Buttons, b => Assert.Equal(FloatingToolbarGeometry.StripPadding, b.Y));
        Assert.True(layout.Handle.Right <= layout.Buttons[0].X);
        AssertInsideAndApart(layout);
    }

    [Fact]
    public void VerticalStrip_IsTheHorizontalStripTurned()
    {
        var horizontal = FloatingToolbarGeometry.Compute(FloatingToolbarLayout.Horizontal, 6, Defaults);
        var vertical = FloatingToolbarGeometry.Compute(FloatingToolbarLayout.Vertical, 6, Defaults);

        Assert.Equal(horizontal.Width, vertical.Height);
        Assert.Equal(horizontal.Height, vertical.Width);
        Assert.All(vertical.Buttons, b => Assert.Equal(FloatingToolbarGeometry.StripPadding, b.X));
        AssertInsideAndApart(vertical);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(20)]
    public void Dial_ButtonsCircleTheCentreWithoutTouching(int count)
    {
        for (double size = FloatingToolbarSettings.MinDialButtonSize; size <= FloatingToolbarSettings.MaxDialButtonSize; size += 8)
        {
            var layout = FloatingToolbarGeometry.Compute(FloatingToolbarLayout.Dial, count, Defaults with { DialButtonSize = size });
            Assert.Equal(layout.Width, layout.Height);
            double centre = layout.Width / 2;
            double radius = FloatingToolbarGeometry.DialRadius(count, size);
            foreach (var button in layout.Buttons)
            {
                double distance = Math.Sqrt(Math.Pow(button.CenterX - centre, 2) + Math.Pow(button.CenterY - centre, 2));
                Assert.InRange(distance, radius - 0.01, radius + 0.01);
                // Dial buttons and the centre are round, so compare circles rather than boxes.
                Assert.True(distance >= (size + layout.Handle.Width) / 2 + FloatingToolbarGeometry.DialGap - 0.01,
                    $"button touches the centre at {count} buttons, size {size}");
                // Every button stays inside the round background.
                Assert.True(distance + size / 2 <= centre + 0.01);
            }

            for (int i = 0; i < layout.Buttons.Count; i++)
            {
                for (int j = i + 1; j < layout.Buttons.Count; j++)
                {
                    var a = layout.Buttons[i];
                    var b = layout.Buttons[j];
                    double apart = Math.Sqrt(Math.Pow(a.CenterX - b.CenterX, 2) + Math.Pow(a.CenterY - b.CenterY, 2));
                    Assert.True(apart >= size + FloatingToolbarGeometry.DialGap - 0.01, $"buttons {i} and {j} touch at {count} buttons, size {size}");
                }
            }
        }
    }

    [Fact]
    public void Dial_FirstButtonSitsAtTheTop()
    {
        var layout = FloatingToolbarGeometry.Compute(FloatingToolbarLayout.Dial, 6, Defaults);
        Assert.Equal(layout.Width / 2, layout.Buttons[0].CenterX, 3);
        Assert.True(layout.Buttons[0].CenterY < layout.Height / 2);
    }

    [Fact]
    public void Panel_FillsRowsLeftToRightUnderTheHeader()
    {
        var layout = FloatingToolbarGeometry.Compute(FloatingToolbarLayout.Panel, 8, Defaults);

        Assert.Equal(3, layout.Columns);
        Assert.Equal(3, layout.Rows);
        Assert.NotNull(layout.PinButton);
        Assert.NotNull(layout.MenuButton);
        Assert.All(layout.Buttons, b => Assert.True(b.Y >= FloatingToolbarGeometry.PanelPadding + FloatingToolbarGeometry.PanelHeaderHeight));
        Assert.Equal(layout.Buttons[0].Y, layout.Buttons[2].Y);
        Assert.True(layout.Buttons[3].Y > layout.Buttons[0].Y);
        AssertInsideAndApart(layout);
    }

    [Fact]
    public void Panel_SideEdgeReflowsColumns()
    {
        var start = FloatingToolbarGeometry.Compute(FloatingToolbarLayout.Panel, 8, Defaults);
        var wider = FloatingToolbarGeometry.Resize(FloatingToolbarLayout.Panel, 8, Defaults, ToolbarResizeEdge.Right, start.Width + 210, start.Height);
        var narrower = FloatingToolbarGeometry.Resize(FloatingToolbarLayout.Panel, 8, Defaults, ToolbarResizeEdge.Left, start.Width - 104, start.Height);

        Assert.Equal(5, wider.PanelColumns);
        Assert.Equal(2, narrower.PanelColumns);
        Assert.Equal(Defaults.PanelTileSize, wider.PanelTileSize);
    }

    [Fact]
    public void Panel_GrabbingTheBottomEdgeWithoutMovingChangesNothing()
    {
        // Five columns and four columns both give two rows for eight buttons.
        var sizing = Defaults with { PanelColumns = 5 };
        var layout = FloatingToolbarGeometry.Compute(FloatingToolbarLayout.Panel, 8, sizing);
        var next = FloatingToolbarGeometry.Resize(FloatingToolbarLayout.Panel, 8, sizing, ToolbarResizeEdge.Bottom, layout.Width, layout.Height);

        Assert.Equal(sizing, next);
    }

    [Fact]
    public void Panel_DraggingTheBottomEdgeDownAddsRows()
    {
        var layout = FloatingToolbarGeometry.Compute(FloatingToolbarLayout.Panel, 8, Defaults);
        double rowHeight = FloatingToolbarGeometry.PanelTileHeight(Defaults.PanelTileSize) + FloatingToolbarGeometry.PanelGap;
        var next = FloatingToolbarGeometry.Resize(FloatingToolbarLayout.Panel, 8, Defaults, ToolbarResizeEdge.Bottom, layout.Width, layout.Height + rowHeight);

        Assert.Equal(2, next.PanelColumns);
    }

    [Fact]
    public void Panel_CornerScalesTheTiles()
    {
        var layout = FloatingToolbarGeometry.Compute(FloatingToolbarLayout.Panel, 8, Defaults);
        var next = FloatingToolbarGeometry.Resize(FloatingToolbarLayout.Panel, 8, Defaults, ToolbarResizeEdge.BottomRight, layout.Width - 60, layout.Height);

        Assert.Equal(Defaults.PanelColumns, next.PanelColumns);
        Assert.Equal(76, next.PanelTileSize);
    }

    [Theory]
    [InlineData(FloatingToolbarLayout.Horizontal, ToolbarResizeEdge.Right)]
    [InlineData(FloatingToolbarLayout.Vertical, ToolbarResizeEdge.Bottom)]
    [InlineData(FloatingToolbarLayout.Dial, ToolbarResizeEdge.Rim)]
    [InlineData(FloatingToolbarLayout.Panel, ToolbarResizeEdge.BottomRight)]
    public void Resize_StaysWithinSensibleLimits(FloatingToolbarLayout layout, ToolbarResizeEdge edge)
    {
        var huge = FloatingToolbarGeometry.Resize(layout, 8, Defaults, edge, 100_000, 100_000);
        var tiny = FloatingToolbarGeometry.Resize(layout, 8, Defaults, edge, 1, 1);

        Assert.InRange(huge.StripButtonSize, FloatingToolbarSettings.MinStripButtonSize, FloatingToolbarSettings.MaxStripButtonSize);
        Assert.InRange(huge.DialButtonSize, FloatingToolbarSettings.MinDialButtonSize, FloatingToolbarSettings.MaxDialButtonSize);
        Assert.InRange(huge.PanelTileSize, FloatingToolbarSettings.MinPanelTileSize, FloatingToolbarSettings.MaxPanelTileSize);
        Assert.InRange(tiny.StripButtonSize, FloatingToolbarSettings.MinStripButtonSize, FloatingToolbarSettings.MaxStripButtonSize);
        Assert.InRange(tiny.DialButtonSize, FloatingToolbarSettings.MinDialButtonSize, FloatingToolbarSettings.MaxDialButtonSize);
        Assert.InRange(tiny.PanelTileSize, FloatingToolbarSettings.MinPanelTileSize, FloatingToolbarSettings.MaxPanelTileSize);
        Assert.InRange(tiny.PanelColumns, 1, 8);
    }

    [Fact]
    public void StripResize_GrowsButtonsWithTheDrag()
    {
        var start = FloatingToolbarGeometry.Compute(FloatingToolbarLayout.Horizontal, 8, Defaults);
        var next = FloatingToolbarGeometry.Resize(FloatingToolbarLayout.Horizontal, 8, Defaults, ToolbarResizeEdge.Right, start.Width + 200, start.Height);

        Assert.Equal(64, next.StripButtonSize);
    }

    [Fact]
    public void Compute_ShrinksAStripThatWouldNotFitTheScreen()
    {
        var layout = FloatingToolbarGeometry.Compute(FloatingToolbarLayout.Horizontal, 20, Defaults with { StripButtonSize = 72 }, maxWidth: 900);

        Assert.True(layout.Width <= 900);
        Assert.True(layout.ButtonSize < 72);
    }

    [Fact]
    public void Compute_TreatsNoButtonsAsOneSoTheToolbarCanStillBeFilled()
    {
        var layout = FloatingToolbarGeometry.Compute(FloatingToolbarLayout.Horizontal, 0, Defaults);
        Assert.Single(layout.Buttons);
    }

    private static void AssertInsideAndApart(FloatingToolbarLayoutResult layout)
    {
        for (int i = 0; i < layout.Buttons.Count; i++)
        {
            var a = layout.Buttons[i];
            Assert.True(a.X >= -0.01 && a.Y >= -0.01 && a.Right <= layout.Width + 0.01 && a.Bottom <= layout.Height + 0.01,
                $"button {i} leaves the toolbar");
            for (int j = i + 1; j < layout.Buttons.Count; j++)
                Assert.False(a.Overlaps(layout.Buttons[j]), $"buttons {i} and {j} overlap");
        }
    }
}

public sealed class FloatingToolbarPlacementTests
{
    private static readonly ToolbarMonitor Primary = new(@"\\.\DISPLAY1", new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1040), true);
    private static readonly ToolbarMonitor Right = new(@"\\.\DISPLAY2", new Rectangle(1920, 0, 2560, 1440), new Rectangle(1920, 0, 2560, 1400), false);
    private static readonly Size Toolbar = new(380, 52);

    [Fact]
    public void NoSavedPlace_OpensTopCentreOfThePrimaryMonitor()
    {
        var point = FloatingToolbarPlacement.Resolve(null, null, null, Toolbar, [Right, Primary]);
        Assert.Equal(new Point(770, FloatingToolbarPlacement.DefaultTopMargin), point);
    }

    [Fact]
    public void SavedPlaceOnAConnectedMonitor_IsKept()
    {
        var point = FloatingToolbarPlacement.Resolve(2500, 700, Right.DeviceName, Toolbar, [Primary, Right]);
        Assert.Equal(new Point(2500, 700), point);
    }

    [Fact]
    public void SavedPlaceHangingOffTheEdge_IsNudgedFullyOnScreen()
    {
        var point = FloatingToolbarPlacement.Resolve(1600, 1000, Primary.DeviceName, Toolbar, [Primary]);
        Assert.Equal(new Point(1920 - 380, 1040 - 52), point);
    }

    [Fact]
    public void MonitorUnplugged_BringsTheToolbarBackToThePrimaryMonitor()
    {
        var point = FloatingToolbarPlacement.Resolve(2500, 700, Right.DeviceName, Toolbar, [Primary]);
        Assert.Equal(new Point(770, FloatingToolbarPlacement.DefaultTopMargin), point);
    }

    [Fact]
    public void SavedMonitorStillThereButPositionLost_UsesThatMonitor()
    {
        var point = FloatingToolbarPlacement.Resolve(-5000, -5000, Right.DeviceName, Toolbar, [Primary, Right]);
        Assert.Equal(new Point(1920 + (2560 - 380) / 2, FloatingToolbarPlacement.DefaultTopMargin), point);
    }

    [Fact]
    public void BarelyVisibleToolbar_IsTreatedAsLost()
    {
        // Only a 10 pixel sliver would show, far less than a quarter of the toolbar.
        var point = FloatingToolbarPlacement.Resolve(1910, 500, null, Toolbar, [Primary]);
        Assert.Equal(new Point(770, FloatingToolbarPlacement.DefaultTopMargin), point);
    }

    [Fact]
    public void ToolbarBiggerThanTheWorkArea_AlignsToItsTopLeft()
    {
        var point = FloatingToolbarPlacement.ClampInto(new Rectangle(50, 50, 4000, 3000), Primary.WorkArea);
        Assert.Equal(new Point(0, 0), point);
    }
}

public sealed class FloatingToolbarActionTests
{
    [Fact]
    public void NormalizeIds_DropsUnknownAndRepeatedIdsAndFixesCase()
    {
        var ids = FloatingToolbarActions.NormalizeIds(["RECT", "nope", "rect", "_activeWindow", "_ACTIVEWINDOW", "ocr"]);
        Assert.Equal(new[] { "rect", "_activeWindow", "ocr" }, ids);
    }

    [Fact]
    public void NormalizeIds_KeepsNullAsTheDefaultSet()
    {
        Assert.Null(FloatingToolbarActions.NormalizeIds(null));
        Assert.Equal(FloatingToolbarActions.DefaultIds, FloatingToolbarActions.Resolve(null).Select(a => a.Id));
    }

    [Fact]
    public void Resolve_AnEmptyListMeansNoButtons()
    {
        Assert.Empty(FloatingToolbarActions.Resolve([]));
    }

    [Fact]
    public void Catalog_CoversEveryCaptureType()
    {
        var kinds = FloatingToolbarActions.All.Select(a => a.Kind).ToHashSet();
        foreach (var kind in Enum.GetValues<FloatingToolbarActionKind>())
            Assert.Contains(kind, kinds);

        var modes = FloatingToolbarActions.All.Where(a => a.Mode is not null).Select(a => a.Mode!.Value).ToHashSet();
        foreach (var tool in ToolDef.AllTools.Where(t => t.Group == 0))
            Assert.Contains(tool.Mode!.Value, modes);
        Assert.Contains(CaptureMode.Ruler, modes);
    }

    [Fact]
    public void Catalog_HasUniqueIdsAndAnIconForEveryButton()
    {
        Assert.Equal(FloatingToolbarActions.All.Count, FloatingToolbarActions.All.Select(a => a.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(FloatingToolbarActions.All, a => Assert.True(StreamlineIcons.HasIcon(a.IconId), $"{a.Id} has no icon '{a.IconId}'"));
        Assert.All(FloatingToolbarActions.All.Where(a => a.Kind == FloatingToolbarActionKind.Overlay), a => Assert.NotNull(a.Mode));
    }

    [Fact]
    public void Catalog_EveryLabelIsTranslated()
    {
        var english = JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Localization", "en.json")))!;
        foreach (var action in FloatingToolbarActions.All)
        {
            Assert.True(english.ContainsKey(action.Label), $"'{action.Label}' is missing from the catalogs");
            Assert.True(english.ContainsKey(action.ShortLabel), $"'{action.ShortLabel}' is missing from the catalogs");
        }

        foreach (var menuText in new[] { "Capture toolbar", "Pin", "Always in front", "Layout", "Horizontal strip", "Vertical strip", "Dial", "Panel", "Customize buttons...", "Reset size and position", "Show/hide toolbar", "Close toolbar", "Quit", "Locks the toolbar in place so it cannot be moved or resized by accident." })
            Assert.True(english.ContainsKey(menuText), $"'{menuText}' is missing from the catalogs");
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(3, 5)]
    [InlineData(5, 10)]
    [InlineData(10, 0)]
    [InlineData(7, 0)]
    public void DelayButton_CyclesThroughTheSettingsChoices(int current, int expected)
    {
        Assert.Equal(expected, FloatingToolbarActions.NextDelay(current));
    }
}

public sealed class FloatingToolbarSettingsTests
{
    [Fact]
    public void Defaults_AreClosedUnpinnedInFrontAndHorizontal()
    {
        var settings = new AppSettings().FloatingToolbar;
        Assert.False(settings.Visible);
        Assert.False(settings.Pinned);
        Assert.True(settings.AlwaysOnTop);
        Assert.Equal(FloatingToolbarLayout.Horizontal, settings.Layout);
        Assert.Null(settings.ButtonIds);
    }

    [Fact]
    public void Normalize_RepairsHandEditedValues()
    {
        var settings = FloatingToolbarSettings.Normalize(new FloatingToolbarSettings
        {
            Layout = (FloatingToolbarLayout)42,
            StripButtonSize = 500,
            DialButtonSize = double.NaN,
            PanelTileSize = 3,
            PanelColumns = -2,
            ButtonIds = ["rect", "bogus", "rect"],
            PositionX = 100,
            PositionY = null,
        });

        Assert.Equal(FloatingToolbarLayout.Horizontal, settings.Layout);
        Assert.Equal(FloatingToolbarSettings.MaxStripButtonSize, settings.StripButtonSize);
        Assert.Equal(FloatingToolbarSettings.DefaultDialButtonSize, settings.DialButtonSize);
        Assert.Equal(FloatingToolbarSettings.MinPanelTileSize, settings.PanelTileSize);
        Assert.Equal(FloatingToolbarSettings.DefaultPanelColumns, settings.PanelColumns);
        Assert.Equal(new[] { "rect" }, settings.ButtonIds);
        Assert.Null(settings.PositionX);
    }

    [Fact]
    public void SettingsFile_KeepsEveryToolbarChoiceAcrossARestart()
    {
        var original = new AppSettings();
        original.FloatingToolbar.Visible = true;
        original.FloatingToolbar.Pinned = true;
        original.FloatingToolbar.AlwaysOnTop = false;
        original.FloatingToolbar.Layout = FloatingToolbarLayout.Dial;
        original.FloatingToolbar.ButtonIds = ["_recordGif", "rect"];
        original.FloatingToolbar.DialButtonSize = 52;
        original.FloatingToolbar.PositionX = -1200;
        original.FloatingToolbar.PositionY = 300;
        original.FloatingToolbar.MonitorDevice = @"\\.\DISPLAY3";

        Assert.True(SettingsService.TryDeserialize(JsonSerializer.Serialize(original), out var loaded));
        var toolbar = loaded.FloatingToolbar;
        Assert.True(toolbar.Visible);
        Assert.True(toolbar.Pinned);
        Assert.False(toolbar.AlwaysOnTop);
        Assert.Equal(FloatingToolbarLayout.Dial, toolbar.Layout);
        Assert.Equal(new[] { "_recordGif", "rect" }, toolbar.ButtonIds);
        Assert.Equal(52, toolbar.DialButtonSize);
        Assert.Equal(-1200, toolbar.PositionX);
        Assert.Equal(300, toolbar.PositionY);
        Assert.Equal(@"\\.\DISPLAY3", toolbar.MonitorDevice);
    }

    [Fact]
    public void OlderSettingsFile_WithoutAToolbarSection_GetsDefaults()
    {
        Assert.True(SettingsService.TryDeserialize("{\"FloatingToolbar\": null}", out var loaded));
        Assert.NotNull(loaded.FloatingToolbar);
        Assert.False(loaded.FloatingToolbar.Visible);
    }

    [Fact]
    public void ResetSizeAndPosition_KeepsButtonsAndLayout()
    {
        var settings = new FloatingToolbarSettings
        {
            Layout = FloatingToolbarLayout.Panel,
            ButtonIds = ["ocr"],
            PanelColumns = 5,
            PanelTileSize = 120,
            PositionX = 10,
            PositionY = 10,
        };
        settings.ResetSizeAndPosition();

        Assert.Equal(FloatingToolbarLayout.Panel, settings.Layout);
        Assert.Equal(new[] { "ocr" }, settings.ButtonIds);
        Assert.Equal(FloatingToolbarSettings.DefaultPanelColumns, settings.PanelColumns);
        Assert.Equal(FloatingToolbarSettings.DefaultPanelTileSize, settings.PanelTileSize);
        Assert.Null(settings.PositionX);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    public void Toolbar_StaysOutOfCapturesEvenWhenOddSnapUiIsAllowedIn(bool showOddSnapUi, bool alwaysExcluded, bool expected)
    {
        Assert.Equal(expected, OddSnapUiCaptureVisibility.ShouldExclude(showOddSnapUi, alwaysExcluded));
    }
}

public sealed class FloatingToolbarVisibilityTests
{
    [Fact]
    public void BrandNewInstall_StartsWithTheToolbarOff()
    {
        Assert.False(FloatingToolbarVisibility.ShouldOpenAtStartup(new AppSettings().FloatingToolbar));
    }

    [Fact]
    public void TurnedOn_OpensAgainAtTheNextStart()
    {
        var settings = new FloatingToolbarSettings();
        FloatingToolbarVisibility.MarkOpened(settings);
        Assert.True(FloatingToolbarVisibility.ShouldOpenAtStartup(settings));
    }

    [Fact]
    public void QuittingOddSnap_KeepsAToolbarThatWasShowing()
    {
        var settings = new FloatingToolbarSettings { Visible = true };

        Assert.False(FloatingToolbarVisibility.ApplyClose(settings, FloatingToolbarCloseReason.AppClosing));
        Assert.True(FloatingToolbarVisibility.ShouldOpenAtStartup(settings));
    }

    [Fact]
    public void TurningItOff_IsTheOnlyThingThatKeepsItClosed()
    {
        var settings = new FloatingToolbarSettings { Visible = true };

        Assert.True(FloatingToolbarVisibility.ApplyClose(settings, FloatingToolbarCloseReason.TurnedOff));
        Assert.False(FloatingToolbarVisibility.ShouldOpenAtStartup(settings));
        Assert.False(FloatingToolbarVisibility.ApplyClose(settings, FloatingToolbarCloseReason.TurnedOff));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnOffState_SurvivesTheSettingsFileWhetherPinnedOrNot(bool pinned)
    {
        var original = new AppSettings();
        original.FloatingToolbar.Pinned = pinned;
        FloatingToolbarVisibility.MarkOpened(original.FloatingToolbar);
        FloatingToolbarVisibility.ApplyClose(original.FloatingToolbar, FloatingToolbarCloseReason.AppClosing);

        Assert.True(SettingsService.TryDeserialize(JsonSerializer.Serialize(original), out var loaded));
        Assert.True(FloatingToolbarVisibility.ShouldOpenAtStartup(loaded.FloatingToolbar));
        Assert.Equal(pinned, loaded.FloatingToolbar.Pinned);
    }

    [Fact]
    public void SettingsService_WritesTheToolbarStateImmediatelyWhenFlushed()
    {
        var path = Path.Combine(Path.GetTempPath(), $"oddsnap-toolbar-{Guid.NewGuid():N}.json");
        try
        {
            using (var service = new SettingsService(path, TimeSpan.FromHours(1)))
            {
                FloatingToolbarVisibility.MarkOpened(service.Settings.FloatingToolbar);
                service.Save();
                service.FlushPendingWrites();

                // Read back while the service is still alive: nothing waited for exit.
                Assert.True(SettingsService.TryDeserialize(File.ReadAllText(path), out var onDisk));
                Assert.True(onDisk.FloatingToolbar.Visible);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
