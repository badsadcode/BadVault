using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace Grimoire.Editor;

/// <summary>Draws a box around the bracket at the caret and its partner.</summary>
public sealed class BracketHighlighter : IBackgroundRenderer
{
    private readonly TextEditor _editor;
    private (int a, int b)? _pair;
    private static readonly Pen Border = CreatePen("#80A78BFA");
    private static readonly Brush Fill = Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0xA7, 0x8B, 0xFA)));

    private const string Open = "([{";
    private const string Close = ")]}";

    public BracketHighlighter(TextEditor editor)
    {
        _editor = editor;
        editor.TextArea.Caret.PositionChanged += (_, _) => Update();
    }

    public KnownLayer Layer => KnownLayer.Selection;

    private void Update()
    {
        var old = _pair;
        _pair = FindPair(_editor.Document, _editor.CaretOffset);
        if (old != _pair) _editor.TextArea.TextView.InvalidateLayer(Layer);
    }

    private static (int, int)? FindPair(TextDocument doc, int caret)
    {
        // Check the char before the caret first (just typed / moved past), then the one after.
        foreach (int pos in new[] { caret - 1, caret })
        {
            if (pos < 0 || pos >= doc.TextLength) continue;
            char c = doc.GetCharAt(pos);
            int oi = Open.IndexOf(c), ci = Close.IndexOf(c);
            if (oi >= 0)
            {
                int match = Scan(doc, pos, +1, c, Close[oi]);
                if (match >= 0) return (pos, match);
            }
            else if (ci >= 0)
            {
                int match = Scan(doc, pos, -1, c, Open[ci]);
                if (match >= 0) return (match, pos);
            }
        }
        return null;
    }

    private static int Scan(TextDocument doc, int from, int dir, char self, char partner)
    {
        int depth = 0;
        int limit = 20000; // don't scan the whole of a giant file on every caret move
        for (int i = from; i >= 0 && i < doc.TextLength && limit-- > 0; i += dir)
        {
            char c = doc.GetCharAt(i);
            if (c == self) depth++;
            else if (c == partner && --depth == 0) return i;
        }
        return -1;
    }

    public void Draw(TextView textView, DrawingContext dc)
    {
        if (_pair is not { } p) return;
        foreach (int offset in new[] { p.a, p.b })
        {
            var builder = new BackgroundGeometryBuilder { CornerRadius = 2, AlignToWholePixels = true };
            builder.AddSegment(textView, new TextSegment { StartOffset = offset, Length = 1 });
            var geo = builder.CreateGeometry();
            if (geo is not null) dc.DrawGeometry(Fill, Border, geo);
        }
    }

    internal static Pen CreatePen(string color)
    {
        var pen = new Pen(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)), 1);
        pen.Freeze();
        return pen;
    }

    internal static Brush Freeze(Brush b) { b.Freeze(); return b; }
}

/// <summary>Highlights other occurrences of the selected word (VS Code style).</summary>
public sealed class OccurrenceHighlighter : IBackgroundRenderer
{
    private readonly TextEditor _editor;
    private string? _word;
    private static readonly Brush Fill = BracketHighlighter.Freeze(new SolidColorBrush(Color.FromArgb(0x38, 0x7D, 0xD3, 0xFC)));

    public OccurrenceHighlighter(TextEditor editor)
    {
        _editor = editor;
        editor.TextArea.SelectionChanged += (_, _) =>
        {
            string sel = editor.SelectedText;
            string? word = sel.Length is >= 2 and <= 100 && !sel.Contains('\n') && sel.All(ch => char.IsLetterOrDigit(ch) || ch == '_')
                ? sel : null;
            if (word != _word)
            {
                _word = word;
                editor.TextArea.TextView.InvalidateLayer(Layer);
            }
        };
    }

    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView textView, DrawingContext dc)
    {
        if (_word is null || !textView.VisualLinesValid) return;
        var doc = _editor.Document;
        var lines = textView.VisualLines;
        if (lines.Count == 0) return;
        int start = lines[0].FirstDocumentLine.Offset;
        int end = lines[^1].LastDocumentLine.EndOffset;
        string text = doc.GetText(start, end - start);

        int idx = 0;
        while ((idx = text.IndexOf(_word, idx, StringComparison.Ordinal)) >= 0)
        {
            bool wholeWord = (idx == 0 || !IsWordChar(text[idx - 1]))
                          && (idx + _word.Length >= text.Length || !IsWordChar(text[idx + _word.Length]));
            if (wholeWord)
            {
                var builder = new BackgroundGeometryBuilder { CornerRadius = 2 };
                builder.AddSegment(textView, new TextSegment { StartOffset = start + idx, Length = _word.Length });
                var geo = builder.CreateGeometry();
                if (geo is not null) dc.DrawGeometry(Fill, null, geo);
            }
            idx += _word.Length;
        }
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}
