using System.Windows.Media;
using BadVault.Services;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace BadVault.Editor;

/// <summary>
/// Focus mode's "dim everything but the paragraph you're in". Runs after syntax highlighting and fades whatever
/// colour each piece of text already has, so headings stay heading-coloured, just quieter.
/// </summary>
public sealed class FocusDimmer : DocumentColorizingTransformer
{
    /// <summary>How visible the rest of the page stays.</summary>
    private const double DimOpacity = 0.28;

    private readonly TextEditor _editor;
    private readonly Dictionary<Color, Brush> _dimmed = new();
    private (int First, int Last) _paragraph = (1, 1);

    public FocusDimmer(TextEditor editor)
    {
        _editor = editor;
        Update();
    }

    /// <summary>Call when the caret moves or the text changes; redraws only if the paragraph changed.</summary>
    public void Update(bool force = false)
    {
        var doc = _editor.Document;
        if (doc is null) return;
        var p = FocusParagraph.Find(n => doc.GetText(doc.GetLineByNumber(n)), doc.LineCount, _editor.TextArea.Caret.Line);
        if (p == _paragraph && !force) return;
        _paragraph = p;
        _editor.TextArea.TextView.Redraw();
    }

    /// <summary>The theme changed: dimmed brushes are made from the new colours.</summary>
    public void ClearCache() => _dimmed.Clear();

    protected override void ColorizeLine(DocumentLine line)
    {
        if (line.LineNumber >= _paragraph.First && line.LineNumber <= _paragraph.Last) return;
        if (line.Length == 0) return;
        ChangeLinePart(line.Offset, line.EndOffset, element =>
        {
            if (element.TextRunProperties.ForegroundBrush is SolidColorBrush solid)
                element.TextRunProperties.SetForegroundBrush(Dim(solid.Color));
        });
    }

    private Brush Dim(Color c)
    {
        if (_dimmed.TryGetValue(c, out var b)) return b;
        b = new SolidColorBrush(Color.FromArgb((byte)(c.A * DimOpacity), c.R, c.G, c.B));
        b.Freeze();
        _dimmed[c] = b;
        return b;
    }
}
