using System.Buffers.Binary;
using System.Text;

namespace OddSnap.Mac.Services;

/// <summary>
/// Carries a PNG's pixel density (its pHYs chunk) over to a re-encoded copy. A Retina screenshot
/// is marked 144 dpi so apps place it at its on-screen size; without this an edited capture would
/// paste at twice the size of the original.
/// </summary>
internal static class PngDensity
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>The 9 data bytes of <paramref name="png"/>'s pHYs chunk, or null when it has none.</summary>
    public static byte[]? ReadPhys(byte[] png)
    {
        foreach (var (type, offset, length) in Chunks(png))
        {
            if (type == "pHYs" && length == 9)
                return png.AsSpan(offset + 8, 9).ToArray();
            if (type == "IDAT")
                break;
        }

        return null;
    }

    /// <summary>
    /// <paramref name="target"/> with its pHYs chunk set to <paramref name="phys"/>: replaced if
    /// present, otherwise inserted right after IHDR. Returns the target unchanged on bad input.
    /// </summary>
    public static byte[] WithPhys(byte[] target, byte[]? phys)
    {
        if (phys is not { Length: 9 } || target.Length < 33)
            return target;

        int? insertAt = null;
        (int Offset, int Length)? existing = null;
        foreach (var (type, offset, length) in Chunks(target))
        {
            if (type == "IHDR")
                insertAt = offset + 12 + length;
            else if (type == "pHYs")
                existing = (offset, length);
            else if (type == "IDAT")
                break;
        }

        if (insertAt is null)
            return target;

        var chunk = BuildChunk("pHYs", phys);
        using var output = new MemoryStream(target.Length + chunk.Length);
        if (existing is { } e)
        {
            output.Write(target, 0, e.Offset);
            output.Write(chunk);
            var after = e.Offset + 12 + e.Length;
            output.Write(target, after, target.Length - after);
        }
        else
        {
            output.Write(target, 0, insertAt.Value);
            output.Write(chunk);
            output.Write(target, insertAt.Value, target.Length - insertAt.Value);
        }

        return output.ToArray();
    }

    private static IEnumerable<(string Type, int Offset, int Length)> Chunks(byte[] png)
    {
        var offset = 8;
        while (offset + 12 <= png.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4));
            if (length < 0 || offset + 12 + length > png.Length)
                yield break;
            var type = Encoding.ASCII.GetString(png, offset + 4, 4);
            yield return (type, offset, length);
            if (type == "IEND")
                yield break;
            offset += 12 + length;
        }
    }

    private static byte[] BuildChunk(string type, byte[] data)
    {
        var chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(chunk, (uint)data.Length);
        Encoding.ASCII.GetBytes(type, 0, 4, chunk, 4);
        data.CopyTo(chunk, 8);
        var crc = Crc32(chunk.AsSpan(4, 4 + data.Length));
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), crc);
        return chunk;
    }

    internal static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }

        return table;
    }
}
