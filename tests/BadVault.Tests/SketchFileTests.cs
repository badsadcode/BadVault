using System.Text;
using BadVault.Services.Sketch;
using Xunit;

namespace BadVault.Tests;

public class SketchFileTests
{
    // The smallest real PNG: one transparent pixel (IHDR, IDAT, IEND).
    private static readonly byte[] Pixel = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static readonly SketchInfo Info = new("White", -12.5, 40, 800, 450, "Free");

    [Fact]
    public void Strokes_go_in_and_come_back()
    {
        byte[] ink = Enumerable.Range(0, 3000).Select(i => (byte)(i * 31)).ToArray();
        byte[] sketch = SketchFile.WithStrokes(Pixel, Info, ink);
        var back = SketchFile.ReadStrokes(sketch);
        Assert.NotNull(back);
        Assert.Equal(Info, back.Value.Info);
        Assert.Equal(ink, back.Value.Ink);
    }

    [Fact]
    public void It_stays_a_valid_png_ending_in_IEND_with_right_checksums()
    {
        byte[] sketch = SketchFile.WithStrokes(Pixel, Info, [1, 2, 3]);
        Assert.True(SketchFile.IsPng(sketch));
        Assert.Equal("IEND", Encoding.ASCII.GetString(sketch, sketch.Length - 8, 4));
        int at = 8;
        var types = new List<string>();
        while (at < sketch.Length)
        {
            int length = (sketch[at] << 24) | (sketch[at + 1] << 16) | (sketch[at + 2] << 8) | sketch[at + 3];
            types.Add(Encoding.ASCII.GetString(sketch, at + 4, 4));
            uint crc = (uint)((sketch[at + 8 + length] << 24) | (sketch[at + 9 + length] << 16) | (sketch[at + 10 + length] << 8) | sketch[at + 11 + length]);
            Assert.Equal(SketchFile.Crc(sketch.AsSpan(at + 4, length + 4)), crc);
            at += 12 + length;
        }
        Assert.Equal(new[] { "IHDR", "IDAT", "skET", "IEND" }, types);
        Assert.Equal(sketch.Length, at);
    }

    [Fact]
    public void Saving_again_replaces_the_strokes()
    {
        byte[] once = SketchFile.WithStrokes(Pixel, Info, [1]);
        byte[] twice = SketchFile.WithStrokes(once, Info with { Paper = "Transparent" }, [2, 2]);
        Assert.Equal(once.Length + 1 + ("Transparent".Length - "White".Length), twice.Length); // one chunk, not two
        Assert.Equal("Transparent", SketchFile.ReadStrokes(twice)!.Value.Info.Paper);
        Assert.Equal(new byte[] { 2, 2 }, SketchFile.ReadStrokes(twice)!.Value.Ink);
    }

    [Fact]
    public void The_picture_drawn_on_goes_along_untouched()
    {
        byte[] photo = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray();
        byte[] sketch = SketchFile.WithStrokes(Pixel, Info, [1, 2], photo);
        var back = SketchFile.ReadStrokes(sketch)!.Value;
        Assert.Equal(photo, back.Picture);
        Assert.Equal(new byte[] { 1, 2 }, back.Ink);
        Assert.Null(SketchFile.ReadStrokes(SketchFile.WithStrokes(sketch, Info, [3]))!.Value.Picture); // saved again without it
        sketch[Array.LastIndexOf(sketch, (byte)'G') + 50] ^= 0xFF; // damaged: nothing rather than half
        Assert.Null(SketchFile.ReadStrokes(sketch));
    }

    [Fact]
    public void Plain_is_the_picture_other_programs_see()
    {
        Assert.Equal(Pixel, SketchFile.Plain(SketchFile.WithStrokes(Pixel, Info, [1, 2], [3, 4])));
        Assert.Same(Pixel, SketchFile.Plain(Pixel));
        byte[] jpeg = [0xFF, 0xD8, 1, 2];
        Assert.Same(jpeg, SketchFile.Plain(jpeg));
    }

    [Fact]
    public void Plain_damaged_and_foreign_files_have_no_strokes()
    {
        Assert.Null(SketchFile.ReadStrokes(Pixel));
        Assert.Null(SketchFile.ReadStrokes("not a picture"u8.ToArray()));
        Assert.Null(SketchFile.ReadStrokes([]));
        byte[] sketch = SketchFile.WithStrokes(Pixel, Info, [9, 9, 9]);
        byte[] broken = (byte[])sketch.Clone();
        broken[^20] ^= 0xFF; // inside the strokes: the checksum no longer fits
        Assert.Null(SketchFile.ReadStrokes(broken));
        Assert.Null(SketchFile.ReadStrokes(sketch[..(sketch.Length - 30)])); // cut short
        Assert.Throws<ArgumentException>(() => SketchFile.WithStrokes([1, 2, 3], Info, []));
    }

    [Fact]
    public void New_sketches_are_named_by_the_minute() =>
        Assert.Equal("Sketch 2026-12-21 14.05.png", SketchFile.NewName(new DateTime(2026, 12, 21, 14, 5, 59)));
}
