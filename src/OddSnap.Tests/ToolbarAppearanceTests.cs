using System.IO;
using System.Text.Json;
using System.Windows.Media;
using OddSnap.Models;
using OddSnap.Services;
using OddSnap.UI;
using Xunit;
using Color = System.Windows.Media.Color;

namespace OddSnap.Tests;

public sealed class ToolbarAppearanceTests
{
    [Fact]
    public void CandidateVersionUpgradesPreviousCandidates()
    {
        var version = typeof(AppSettings).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
        Assert.True(NuGet.Versioning.NuGetVersion.Parse(version) > NuGet.Versioning.NuGetVersion.Parse("0.9.2-clipboard.6"));
        Assert.True(NuGet.Versioning.NuGetVersion.Parse(version) > NuGet.Versioning.NuGetVersion.Parse("0.9.2-toolbar.2"));
        Assert.True(NuGet.Versioning.NuGetVersion.Parse(version) > NuGet.Versioning.NuGetVersion.Parse("0.9.2-toolbar.3"));
        Assert.True(NuGet.Versioning.NuGetVersion.Parse(version) > NuGet.Versioning.NuGetVersion.Parse("0.9.2-toolbar.1"));
    }

    [Theory]
    [InlineData(0, 120, 212, true)]
    [InlineData(0, 0, 0, true)]
    [InlineData(255, 255, 255, false)]
    [InlineData(238, 204, 136, false)]
    public void PreferWhiteWhenItMeetsTextContrast(byte r, byte g, byte b, bool white)
        => Assert.Equal(white ? Colors.White : Colors.Black, ToolbarAppearance.Foreground(Color.FromRgb(r, g, b)));

    [Fact]
    public void OlderSettingsKeepExistingAppearanceAndWindowSelection()
    {
        Assert.True(SettingsService.TryDeserialize("{}", out var settings));
        Assert.True(settings.CaptureUnfocusedWindows);
        Assert.Equal(ToolbarColour.Default, settings.FloatingToolbar.Colour);
        Assert.Equal(1, settings.FloatingToolbar.BackgroundOpacity);
    }

    [Theory]
    [InlineData(-3, 0.35)]
    [InlineData(0, 0.35)]
    [InlineData(0.7, 0.7)]
    [InlineData(8, 1)]
    [InlineData(double.NaN, 1)]
    public void ImportedValuesCannotMakeToolbarInvisible(double input, double expected)
    {
        var toolbar = FloatingToolbarSettings.Normalize(new() { BackgroundOpacity = input, CustomColour = "invalid", Colour = (ToolbarColour)999 });
        Assert.Equal(expected, toolbar.BackgroundOpacity);
        Assert.Equal("#0078D4", toolbar.CustomColour);
        Assert.Equal(ToolbarColour.Default, toolbar.Colour);
    }

    [Fact]
    public void AppearanceAndWindowChoiceSurviveSaveAndReload()
    {
        string path = Path.Combine(Path.GetTempPath(), $"oddsnap-appearance-{Guid.NewGuid():N}.json");
        try
        {
            using (var service = new SettingsService(path))
            {
                service.Settings.CaptureUnfocusedWindows = false;
                service.Settings.FloatingToolbar.Colour = ToolbarColour.Custom;
                service.Settings.FloatingToolbar.CustomColour = "#FECEAB";
                service.Settings.FloatingToolbar.BackgroundOpacity = 0.35;
                service.Save();
                service.FlushPendingWritesOrThrow();
            }
            Assert.True(SettingsService.TryDeserialize(File.ReadAllText(path), out var restored));
            Assert.False(restored.CaptureUnfocusedWindows);
            Assert.Equal(ToolbarColour.Custom, restored.FloatingToolbar.Colour);
            Assert.Equal("#FECEAB", restored.FloatingToolbar.CustomColour);
            Assert.Equal(0.35, restored.FloatingToolbar.BackgroundOpacity);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void PaletteKeepsTextContrastAcrossCustomColoursAndInteractionStates()
    {
        // Sample the RGB cube, including both sides of the black/white foreground boundary.
        for (int r = 0; r <= 255; r += 15)
            for (int g = 0; g <= 255; g += 15)
                for (int b = 0; b <= 255; b += 15)
                {
                    var background = Color.FromRgb((byte)r, (byte)g, (byte)b);
                    var text = ToolbarAppearance.Foreground(background);
                    foreach (double state in new[] { 0, 0.16, 0.28, 0.42 })
                    {
                        double a = ToolbarAppearance.Luminance(text);
                        double c = ToolbarAppearance.Luminance(ToolbarAppearance.StateBackground(background, state));
                        Assert.True((Math.Max(a, c) + 0.05) / (Math.Min(a, c) + 0.05) >= 4.5);
                    }
                }
    }
}
