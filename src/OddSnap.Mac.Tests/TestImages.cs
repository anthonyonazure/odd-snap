using SkiaSharp;

namespace OddSnap.Mac.Tests;

internal static class TestImages
{
    /// <summary>A small solid PNG, optionally marked with a pixel density (pHYs).</summary>
    public static byte[] Png(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
