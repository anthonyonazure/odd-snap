using System.Buffers.Binary;
using SkiaSharp;

namespace OddSnap.Mac.Services;

/// <summary>Small image helpers: reading a PNG's size and writing a capture in the chosen format.</summary>
internal static class ImageFiles
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Width and height from a PNG's header, without decoding the pixels.</summary>
    public static bool TryReadPngSize(ReadOnlySpan<byte> png, out int width, out int height)
    {
        width = height = 0;
        // Signature (8) + IHDR length (4) + "IHDR" (4) + width (4) + height (4).
        if (png.Length < 24 || !png[..8].SequenceEqual(PngSignature))
            return false;
        if (png[12] != (byte)'I' || png[13] != (byte)'H' || png[14] != (byte)'D' || png[15] != (byte)'R')
            return false;
        width = (int)BinaryPrimitives.ReadUInt32BigEndian(png.Slice(16, 4));
        height = (int)BinaryPrimitives.ReadUInt32BigEndian(png.Slice(20, 4));
        return width > 0 && height > 0;
    }

    /// <summary>Re-encodes any image SkiaSharp can read (JPEG, BMP, ...) as PNG.</summary>
    public static byte[] ToPng(byte[] image)
    {
        using var bitmap = SKBitmap.Decode(image) ?? throw new InvalidDataException("The image could not be decoded.");
        using var skImage = SKImage.FromBitmap(bitmap);
        using var data = skImage.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static string Extension(MacImageFormat format) => format == MacImageFormat.Jpeg ? ".jpg" : ".png";

    /// <summary>
    /// Writes <paramref name="png"/> to <paramref name="path"/> in <paramref name="format"/>,
    /// through a temporary file so a reader never sees half an image.
    /// </summary>
    public static void Write(byte[] png, string path, MacImageFormat format, int jpegQuality)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var temp = path + ".partial";
        try
        {
            if (format == MacImageFormat.Png)
            {
                File.WriteAllBytes(temp, png);
            }
            else
            {
                using var bitmap = SKBitmap.Decode(png) ?? throw new InvalidDataException("The capture could not be decoded.");
                using var image = SKImage.FromBitmap(bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Jpeg, Math.Clamp(jpegQuality, 1, 100));
                using var stream = File.Create(temp);
                data.SaveTo(stream);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}
