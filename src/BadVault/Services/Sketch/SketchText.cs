using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace BadVault.Services.Sketch;

/// <summary>
/// Words on a sketch. To Windows it's a pen line like any other, going around the text: so the lasso moves and resizes it, undo
/// and saving know it. It only draws itself as the words, which travel along in the strokes' own file format.
/// </summary>
public sealed class SketchText : Stroke
{
    private static readonly Guid TextId = new("6B1F6C1E-7D0B-4E5B-9A2F-5D3C8E0A4B71");
    private const double Em = 32; // measured at this size, then stretched into its box
    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private SketchText(StylusPointCollection around, DrawingAttributes look, string text) : base(around, look) => AddPropertyData(TextId, text);

    public string Text => (string)GetPropertyData(TextId);

    /// <summary>The box the words fill (its corners are the line's points).</summary>
    public Rect Box => new(new Point(StylusPoints.Min(p => p.X), StylusPoints.Min(p => p.Y)), new Point(StylusPoints.Max(p => p.X), StylusPoints.Max(p => p.Y)));

    /// <summary>How big the letters are now, after any resizing.</summary>
    public double FontSize => Em * Box.Height / Measure(Text, Brushes.Black).Height;

    public static SketchText Create(string text, Point topLeft, double fontSize, Color color)
    {
        var size = Measure(text, Brushes.Black);
        double scale = fontSize / Em;
        var look = new DrawingAttributes { Color = color, Width = 1, Height = 1, FitToCurve = false, IgnorePressure = true };
        return new SketchText(Around(new Rect(topLeft.X, topLeft.Y, Math.Max(1, size.WidthIncludingTrailingWhitespace) * scale, size.Height * scale)), look, text);
    }

    private static StylusPointCollection Around(Rect r) =>
        new([new StylusPoint(r.Left, r.Top), new(r.Right, r.Top), new(r.Right, r.Bottom), new(r.Left, r.Bottom), new(r.Left, r.Top)]);

    private static FormattedText Measure(string text, Brush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, Em, brush, 1);

    protected override void DrawCore(DrawingContext dc, DrawingAttributes look)
    {
        var brush = new SolidColorBrush(look.Color);
        brush.Freeze();
        var text = Measure(Text, brush);
        var box = Box;
        dc.PushTransform(new MatrixTransform(box.Width / Math.Max(1, text.WidthIncludingTrailingWhitespace), 0, 0, box.Height / text.Height, box.X, box.Y));
        dc.DrawText(text, new Point());
        dc.Pop();
    }

    /// <summary>Strokes from a file. Windows gives back plain lines: those that carry words become text again.</summary>
    public static StrokeCollection Load(Stream ink)
    {
        var strokes = new StrokeCollection(ink);
        for (int i = 0; i < strokes.Count; i++)
        {
            var s = strokes[i];
            if (s is not SketchText && s.ContainsPropertyData(TextId) && s.GetPropertyData(TextId) is string { Length: > 0 } text)
                strokes[i] = new SketchText(s.StylusPoints.Clone(), s.DrawingAttributes.Clone(), text);
        }
        return strokes;
    }
}
