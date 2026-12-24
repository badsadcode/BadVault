using System.IO;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace BadVault.Services.Sketch;

/// <summary>How a sketch was drawn: what the paper was, and where the picture sits on it (it's cropped to the drawing).</summary>
public sealed record SketchInfo(string Paper, double X, double Y, double Width, double Height, string Size = "Free");

/// <summary>What a sketch's file holds besides the picture itself: the strokes (ISF), and the picture they were drawn on, untouched.</summary>
public readonly record struct SketchData(SketchInfo Info, byte[] Ink, byte[]? Picture);

/// <summary>
/// A sketch is a PNG any program can show, with BadVault's strokes kept inside it: an extra PNG chunk "skET" holding a little
/// JSON (<see cref="SketchInfo"/>) and the strokes in Windows' own ink format (ISF). Drawn on a picture, that picture's file
/// is in there too ("skBG"), without the lines: else opening it again would show them twice. "skET" follows the PNG rules for a
/// private chunk that other programs drop when they change the picture, so stale strokes never come back.
/// No WPF in here, so it can be tested anywhere.
/// </summary>
public static class SketchFile
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] ChunkType = "skET"u8.ToArray();
    private static readonly byte[] PictureChunk = "skBG"u8.ToArray();
    private static readonly byte[] Magic = "BadVault sketch\n"u8.ToArray();
    private const byte Version = 1;

    public static bool IsPng(ReadOnlySpan<byte> file) => file.Length > 8 && file[..8].SequenceEqual(Signature);

    /// <summary>The PNG with the strokes in it, just before its end (any older strokes are replaced).</summary>
    public static byte[] WithStrokes(byte[] png, SketchInfo info, byte[] ink, byte[]? picture = null)
    {
        if (!IsPng(png)) throw new ArgumentException("Not a PNG");
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(info);
        var data = new byte[Magic.Length + 1 + 4 + json.Length + ink.Length];
        Magic.CopyTo(data, 0);
        data[Magic.Length] = Version;
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(Magic.Length + 1), json.Length);
        json.CopyTo(data, Magic.Length + 5);
        ink.CopyTo(data, Magic.Length + 5 + json.Length);

        using var output = new MemoryStream(png.Length + data.Length + (picture?.Length ?? 0) + 24);
        output.Write(Signature);
        foreach (var (type, start, length) in Chunks(png))
        {
            if (IsOurs(type)) continue;
            if (type.SequenceEqual("IEND"u8))
            {
                if (picture is not null) WriteChunk(output, PictureChunk, picture);
                WriteChunk(output, ChunkType, data);
            }
            output.Write(png, start, length + 12);
        }
        return output.ToArray();
    }

    private static bool IsOurs(byte[] type) => type.SequenceEqual(ChunkType) || type.SequenceEqual(PictureChunk);

    /// <summary>The picture alone, as other programs see it: without strokes and what they were drawn on. Anything else comes back as it is.</summary>
    public static byte[] Plain(byte[] file)
    {
        if (!IsPng(file) || !Chunks(file).Any(c => IsOurs(c.Type))) return file;
        using var output = new MemoryStream(file.Length);
        output.Write(Signature);
        foreach (var (type, start, length) in Chunks(file))
            if (!IsOurs(type)) output.Write(file, start, length + 12);
        return output.ToArray();
    }

    /// <summary>The strokes and how they were drawn, or null for a picture without them (or a damaged one).</summary>
    public static SketchData? ReadStrokes(byte[] file)
    {
        if (!IsPng(file)) return null;
        try
        {
            byte[]? picture = null;
            foreach (var (type, start, length) in Chunks(file))
            {
                if (type.SequenceEqual(PictureChunk))
                {
                    if (!IsIntact(file, start, length)) return null;
                    picture = file.AsSpan(start + 8, length).ToArray();
                    continue;
                }
                if (!type.SequenceEqual(ChunkType)) continue;
                var data = file.AsSpan(start + 8, length);
                if (!IsIntact(file, start, length)) return null;
                if (data.Length < Magic.Length + 5 || !data[..Magic.Length].SequenceEqual(Magic) || data[Magic.Length] > Version) return null;
                int jsonLength = BinaryPrimitives.ReadInt32BigEndian(data[(Magic.Length + 1)..]);
                if (jsonLength < 0 || jsonLength > data.Length - Magic.Length - 5) return null;
                var info = JsonSerializer.Deserialize<SketchInfo>(data.Slice(Magic.Length + 5, jsonLength));
                return info is null ? null : new SketchData(info, data[(Magic.Length + 5 + jsonLength)..].ToArray(), picture);
            }
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or IndexOutOfRangeException) { }
        return null;
    }

    private static bool IsIntact(byte[] file, int start, int length) =>
        Crc(file.AsSpan(start + 4, length + 4)) == BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(start + 8 + length));

    /// <summary>Each chunk: its type, where it starts (its length field), and its data length.</summary>
    private static IEnumerable<(byte[] Type, int Start, int Length)> Chunks(byte[] png)
    {
        int at = 8;
        while (at + 12 <= png.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            if (length < 0 || at + 12 + length > png.Length) yield break;
            var type = png.AsSpan(at + 4, 4).ToArray();
            yield return (type, at, length);
            if (type.SequenceEqual("IEND"u8)) yield break;
            at += 12 + length;
        }
    }

    private static void WriteChunk(Stream output, byte[] type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        output.Write(number);
        var typed = new byte[4 + data.Length];
        type.CopyTo(typed, 0);
        data.CopyTo(typed, 4);
        output.Write(typed);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc(typed));
        output.Write(number);
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    /// <summary>The PNG checksum (CRC-32 over a chunk's type and data).</summary>
    public static uint Crc(ReadOnlySpan<byte> bytes)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte b in bytes) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFF;
    }

    /// <summary>"Sketch 2026-12-21 14.30.png": a name that also works inside ![[...]].</summary>
    public static string NewName(DateTime now) => $"Sketch {now:yyyy-MM-dd HH.mm}.png";
}
