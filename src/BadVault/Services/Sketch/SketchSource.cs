using System.IO;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BadVault.Services.Sketch;

/// <summary>
/// A file opened in the Sketchpad: a sketch (its strokes come back, saving writes the same file), or any other picture
/// (it becomes the paper; saving makes a copy next to it and leaves it alone).
/// </summary>
public sealed class SketchSource
{
    public required string File { get; init; }
    public bool IsSketch => Info is not null;
    public SketchInfo? Info { get; private init; }
    public StrokeCollection? Strokes { get; private init; }
    /// <summary>The picture under the strokes: its file, untouched, and ready to draw. Null for a sketch on plain paper.</summary>
    public byte[]? PictureBytes { get; private init; }
    public BitmapSource? Picture { get; private init; }

    /// <summary>Point the note's link at the copy (its file name). False when the link isn't there any more. Null: opened without a note.</summary>
    public Func<string, Task<bool>>? ReplaceLink { get; init; }

    /// <summary>Throws an IOException or NotSupportedException with words for the user when it can't be used.</summary>
    public static SketchSource Open(string file, Func<string, Task<bool>>? replaceLink = null)
    {
        byte[] bytes = System.IO.File.ReadAllBytes(file);
        if (SketchFile.ReadStrokes(bytes) is { } data)
        {
            try
            {
                var strokes = data.Ink.Length == 0 ? new StrokeCollection() : new StrokeCollection(new MemoryStream(data.Ink));
                return new SketchSource
                {
                    File = file, Info = data.Info, Strokes = strokes, PictureBytes = data.Picture,
                    Picture = data.Picture is null ? null : LoadPicture(data.Picture),
                };
            }
            catch (ArgumentException ex)
            {
                App.Note("Sketch: its strokes couldn't be read, so it's opened as a picture", ex);
            }
        }
        byte[] plain = SketchFile.Plain(bytes);
        return new SketchSource { File = file, PictureBytes = plain, Picture = LoadPicture(plain), ReplaceLink = replaceLink };
    }

    /// <summary>Whether a file is one of our sketches (it opens in the Sketchpad then, not in Windows' viewer).</summary>
    public static bool IsSketchFile(string file)
    {
        if (!Path.GetExtension(file).Equals(".png", StringComparison.OrdinalIgnoreCase)) return false;
        try { return SketchFile.ReadStrokes(System.IO.File.ReadAllBytes(file)) is not null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private const int MaxSide = 8000;

    /// <summary>
    /// A picture's file, ready to draw (frozen): turned the way a phone's photo says it should be, which WPF doesn't do by
    /// itself, and never bigger than 8000 pixels a side. The same bytes always give the same picture, so strokes keep fitting.
    /// </summary>
    public static BitmapSource LoadPicture(byte[] bytes)
    {
        try
        {
            var frame = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            var (flip, turn) = Orientation(frame) switch
            {
                2 => (true, 0), 3 => (false, 180), 4 => (true, 180), 5 => (true, 270), 6 => (false, 90), 7 => (true, 90), 8 => (false, 270),
                _ => (false, 0),
            };
            double scale = Math.Min(1, (double)MaxSide / Math.Max(frame.PixelWidth, frame.PixelHeight));
            BitmapSource picture = frame;
            if (flip || turn != 0 || scale < 1)
            {
                var change = new TransformGroup { Children = { new ScaleTransform(flip ? -scale : scale, scale), new RotateTransform(turn) } };
                picture = new TransformedBitmap(frame, change);
            }
            // Its own copy: a transformed bitmap would work it out again every time it's drawn.
            picture = new CachedBitmap(picture, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            picture.Freeze();
            return picture;
        }
        catch (Exception ex) when (ex is not (IOException or OutOfMemoryException))
        {
            throw new NotSupportedException("Windows can't read this kind of picture", ex);
        }
    }

    private static int Orientation(BitmapFrame frame)
    {
        try { return (frame.Metadata as BitmapMetadata)?.GetQuery("/app1/ifd/{ushort=274}") is ushort o ? o : 1; }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException) { return 1; } // not a JPEG
    }
}
