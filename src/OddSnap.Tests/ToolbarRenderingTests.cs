using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Effects;
using OddSnap.Helpers;
using OddSnap.Models;
using OddSnap.Native;
using OddSnap.UI;
using Xunit;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;

namespace OddSnap.Tests;

[Collection("Isolated window capture")]
public sealed partial class ToolbarRenderingTests
{
    [System.Runtime.InteropServices.LibraryImport("user32.dll", EntryPoint = "mouse_event")]
    private static partial void MouseEvent(uint flags, uint dx, uint dy, uint data, nuint extraInfo);

    [Fact]
    public async Task RenderAllLayoutsAndRefreshFromBackgroundThread()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("ODDSNAP_IT_WINDOW_CAPTURE") == "1"
            && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true"
            && Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted",
            "Toolbar rendering runs only on the disposable Windows CI runner.");
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            using var host = new System.Windows.Forms.Form { Text = "Toolbar test host" };
            host.Shown += async (_, _) =>
            {
                FloatingToolbarWindow? toolbar = null;
                try
                {
                    var settings = new AppSettings();
                    toolbar = new FloatingToolbarWindow(settings);
                    toolbar.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Dark });
                    host.Activate();
                    var foreground = User32.GetForegroundWindow();
                    toolbar.ShowToolbar();
                    await Task.Delay(150);
                    Assert.Equal(foreground, User32.GetForegroundWindow());
                    Assert.True(toolbar.IsExcludedFromCapture);
                    Assert.True(toolbar.Topmost);
                    Assert.Equal(1, toolbar.Opacity); // Never fade the window and its labels.
                    string output = Path.Combine(Environment.GetEnvironmentVariable("GITHUB_WORKSPACE")!, "artifacts", "toolbar-screenshots");
                    Directory.CreateDirectory(output);
                    foreach (var layout in Enum.GetValues<FloatingToolbarLayout>())
                    {
                        System.Windows.Forms.Cursor.Position = new System.Drawing.Point(0, 0);
                        await Task.Delay(100);
                        settings.FloatingToolbar.Layout = layout;
                        foreach (var colour in new[] { ToolbarColour.Default, ToolbarColour.Blue, ToolbarColour.Light, ToolbarColour.Custom, ToolbarColour.Windows })
                        {
                            settings.FloatingToolbar.Colour = colour;
                            settings.FloatingToolbar.CustomColour = "#EECC88";
                            foreach (double opacity in new[] { 1.0, 0.675, 0.35 })
                            {
                                settings.FloatingToolbar.BackgroundOpacity = opacity;
                                toolbar.Relayout();
                                toolbar.UpdateLayout();
                                var root = (FrameworkElement)toolbar.Content;
                                var canvas = (Canvas)((Canvas)root).Children[0];
                                Assert.All(canvas.Children.OfType<FloatingToolbarButton>(), button =>
                                {
                                    Assert.False(button.Focusable);
                                    Assert.False(button.IsTabStop);
                                    Assert.Equal(1, button.Opacity);
                                });
                                var surface = (System.Windows.Shapes.Shape)canvas.Children[0];
                                if (colour != ToolbarColour.Default || opacity != 1)
                                {
                                    Assert.Equal((byte)Math.Round(opacity * 255), ((SolidColorBrush)surface.Fill).Color.A);
                                    Assert.All(canvas.Children.OfType<FloatingToolbarButton>(), button =>
                                        Assert.Equal(0, ((SolidColorBrush)button.Background).Color.A));
                                    Assert.Equal(0, ((SolidColorBrush)canvas.Resources["ToolbarTitleBackground"]).Color.A);
                                }
                                if (opacity < 1)
                                {
                                    var halo = Assert.IsType<DropShadowEffect>(canvas.Resources["ToolbarContentHalo"]);
                                    Assert.Equal(1, halo.ShadowDepth);
                                    Assert.Equal(0, halo.BlurRadius);
                                    Assert.Equal(1, halo.Opacity);
                                    Assert.Equal(ToolbarAppearance.Foreground(ToolbarAppearance.Background(settings.FloatingToolbar)) == Colors.White
                                        ? Colors.Black : Colors.White, halo.Color);
                                    AssertContentHalo(canvas);
                                    var geometry = (FloatingToolbarLayoutResult)typeof(FloatingToolbarWindow)
                                        .GetField("_layout", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(toolbar)!;
                                    // The separate resize hit-test rim adds 1/255 alpha at the edge;
                                    // measure the painted toolbar, without that invisible input layer.
                                    AssertUniformBackground(canvas, geometry, opacity);
                                }
                                foreach (string backdrop in new[] { "light", "dark", "busy" })
                                    SaveRender(root, Path.Combine(output, $"{layout}-{colour}-transparency-{(1 - opacity) * 100:0.#}-{backdrop}.png"), backdrop);
                            }
                        }
                        toolbar.Left = 20;
                        toolbar.Top = 20;
                        await Task.Delay(100);
                        var stateRoot = (FrameworkElement)toolbar.Content;
                        var stateCanvas = (Canvas)((Canvas)stateRoot).Children[0];
                        var action = stateCanvas.Children.OfType<FloatingToolbarButton>().Last();
                        var point = action.PointToScreen(new System.Windows.Point(action.ActualWidth / 2, action.ActualHeight / 2));
                        System.Windows.Forms.Cursor.Position = new System.Drawing.Point((int)point.X, (int)point.Y);
                        await Task.Delay(100);
                        Assert.True(action.IsMouseOver);
                        SaveRender(stateRoot, Path.Combine(output, $"{layout}-hover.png"));
                        try
                        {
                            MouseEvent(0x0002, 0, 0, 0, 0);
                            await Task.Delay(100);
                            Assert.True(action.IsPressed);
                            SaveRender(stateRoot, Path.Combine(output, $"{layout}-pressed.png"));
                        }
                        finally { MouseEvent(0x0004, 0, 0, 0, 0); }
                        await Task.Delay(100);
                        action.IsEnabled = false;
                        action.UpdateLayout();
                        await Task.Delay(100);
                        Assert.False(action.IsPressed);
                        SaveRender(stateRoot, Path.Combine(output, $"{layout}-disabled.png"));
                        Assert.Equal(foreground, User32.GetForegroundWindow());
                    }
                    // Invoke the same event subscribers as UISettings, on a worker thread.
                    settings.FloatingToolbar.Colour = ToolbarColour.Custom;
                    settings.FloatingToolbar.CustomColour = "#12AB34";
                    var changed = (Action)typeof(ToolbarAppearance).GetField("Changed", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
                    await Task.Run(changed);
                    await Task.Delay(100);
                    var updatedCanvas = (Canvas)((Canvas)toolbar.Content).Children[0];
                    var updatedBrush = (SolidColorBrush)updatedCanvas.Resources["SolidBackgroundFillColorBaseBrush"];
                    Assert.Equal(Color.FromArgb(89, 0x12, 0xAB, 0x34), updatedBrush.Color);
                    ToolbarAppearance.Apply(updatedCanvas, settings.FloatingToolbar, highContrast: true);
                    toolbar.UpdateLayout();
                    await Task.Delay(100);
                    Assert.Equal(System.Windows.SystemColors.WindowColor, ((SolidColorBrush)updatedCanvas.Resources["SolidBackgroundFillColorBaseBrush"]).Color);
                    Assert.Equal(System.Windows.SystemColors.WindowTextColor, ((SolidColorBrush)updatedCanvas.Resources["TextFillColorPrimaryBrush"]).Color);
                    Assert.Equal(255, ((SolidColorBrush)((System.Windows.Shapes.Shape)updatedCanvas.Children[0]).Fill).Color.A);
                    Assert.Null(updatedCanvas.Resources["ToolbarContentHalo"]);
                    SaveRender((FrameworkElement)toolbar.Content, Path.Combine(output, "high-contrast-palette.png"));
                    toolbar.Close();
                    toolbar = null;
                    await Task.Run(changed); // A queued notification after closure must be harmless.
                    finished.TrySetResult();
                }
                catch (Exception ex) { finished.TrySetException(ex); }
                finally { toolbar?.Close(); host.Close(); }
            };
            System.Windows.Forms.Application.Run(host);
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(90), TestContext.Current.CancellationToken);
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
    }

    private static void AssertContentHalo(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ContentPresenter presenter)
                Assert.IsType<DropShadowEffect>(presenter.Effect);
            AssertContentHalo(child);
        }
    }

    private static void AssertUniformBackground(FrameworkElement root, FloatingToolbarLayoutResult geometry, double opacity)
    {
        var image = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(root);
        byte expected = (byte)Math.Round(opacity * 255);
        foreach (var box in geometry.Buttons)
        {
            // Clear space inside each action button, away from its icon/text halo.
            var pixel = new byte[4];
            image.CopyPixels(new Int32Rect((int)box.X + 5, (int)box.Y + 3, 1, 1), pixel, 4, 0);
            Assert.Equal(expected, pixel[3]);
        }
    }

    private static void SaveRender(FrameworkElement root, string path, string backdrop = "busy")
    {
        int width = (int)Math.Ceiling(root.ActualWidth);
        int height = (int)Math.Ceiling(root.ActualHeight);
        var toolbar = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        toolbar.Render(root); // Actual laid-out WPF tree, not a mock or a drawing of the toolbar.
        var composite = new DrawingVisual();
        using (var context = composite.RenderOpen())
        {
            context.DrawRectangle(backdrop == "dark" ? Brushes.Black : Brushes.White, null, new Rect(0, 0, width, height));
            if (backdrop == "busy")
            {
                var colours = new[] { Brushes.White, Brushes.Black, Brushes.Gold, Brushes.DeepSkyBlue, Brushes.Magenta, Brushes.LimeGreen };
                for (int y = 0; y < height; y += 8)
                    for (int x = 0; x < width; x += 8)
                        context.DrawRectangle(colours[(x / 8 + y / 8 * 5) % colours.Length], null, new Rect(x, y, 8, 8));
            }
            context.DrawImage(toolbar, new Rect(0, 0, width, height));
        }
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(composite);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
