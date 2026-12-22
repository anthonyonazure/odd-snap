using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using OddSnap.Models;
using OddSnap.Services;
using Xunit;

namespace OddSnap.Tests;

public sealed class CapturePersistenceRegressionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnwritableSaveFolderKeepsPixelsAvailableForCopy(bool sticker)
    {
        var root = Path.Combine(Path.GetTempPath(), "OddSnapPersistence_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var obstruction = Path.Combine(root, "not-a-directory");
            File.WriteAllText(obstruction, "keep this file");
            using var settings = new SettingsService(Path.Combine(root, "settings.json"));
            settings.Settings.CaptureMaxLongEdge = 0;
            settings.Settings.CaptureImageFormat = CaptureImageFormat.Png;
            // No Application constructor, windows, hotkeys, captures or real clipboard access.
            var app = (App)RuntimeHelpers.GetUninitializedObject(typeof(App));
            typeof(App).GetField("_settingsService", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(app, settings);
            using var source = new Bitmap(2, 2);
            source.SetPixel(0, 0, Color.Magenta);
            var method = typeof(App).GetMethod("PersistCaptureAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var task = (Task)method.Invoke(app, [source, Path.Combine(obstruction, "capture.png"), false, sticker, null])!;
            await task;
            var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
            using var output = (Bitmap)result.GetType().GetProperty("Output")!.GetValue(result)!;
            Assert.Equal(Color.Magenta.ToArgb(), output.GetPixel(0, 0).ToArgb());
            Assert.Null(result.GetType().GetProperty("FilePath")!.GetValue(result));
            var payload = ClipboardService.PrepareImageClipboardPayload(output);
            Assert.NotNull(payload.PngBytes);
            Assert.Equal("keep this file", File.ReadAllText(obstruction));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
