using System.Text;
using System.Windows;
using System.Windows.Media;
using BadVault.Services;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace BadVault.Editor;

/// <summary>What one line of the rendered diff text is, so the renderer knows how to paint it.</summary>
public enum DiffRowKind { Same, Added, Removed, Fold }

/// <summary>
/// Turns a <see cref="LineDiff"/> result into editor text ("+ ", "- ", "  " prefixes, so it reads
/// without colour too) and collapses long unchanged stretches into a single "⋯ N unchanged lines" row.
/// </summary>
public static class DiffText
{
    public static (string Text, DiffRowKind[] Rows) Build(IReadOnlyList<DiffLine> diff, int context = 3)
    {
        var sb = new StringBuilder();
        var rows = new List<DiffRowKind>();
        void Row(DiffRowKind kind, string text)
        {
            if (rows.Count > 0) sb.Append('\n');
            sb.Append(text);
            rows.Add(kind);
        }

        // Which unchanged lines are close enough to a change to be worth showing.
        var keep = new bool[diff.Count];
        for (int i = 0; i < diff.Count; i++)
        {
            if (diff[i].Kind == DiffKind.Same) continue;
            for (int j = Math.Max(0, i - context); j <= Math.Min(diff.Count - 1, i + context); j++) keep[j] = true;
        }

        for (int i = 0; i < diff.Count;)
        {
            var d = diff[i];
            if (d.Kind != DiffKind.Same || keep[i])
            {
                Row(d.Kind switch { DiffKind.Added => DiffRowKind.Added, DiffKind.Removed => DiffRowKind.Removed, _ => DiffRowKind.Same },
                    (d.Kind switch { DiffKind.Added => "+ ", DiffKind.Removed => "- ", _ => "  " }) + d.Text);
                i++;
                continue;
            }
            int start = i;
            while (i < diff.Count && diff[i].Kind == DiffKind.Same && !keep[i]) i++;
            Row(DiffRowKind.Fold, $"  ⋯ {i - start} unchanged line{(i - start == 1 ? "" : "s")}");
        }
        return (sb.ToString(), rows.ToArray());
    }
}

/// <summary>Paints full-width green/red backgrounds behind added/removed diff rows.</summary>
public sealed class DiffBackgroundRenderer : IBackgroundRenderer
{
    private readonly Brush _added, _removed, _fold;
    public DiffRowKind[] Rows { get; set; } = [];

    public DiffBackgroundRenderer()
    {
        _added = Tint("SuccessColor", 0x2A);
        _removed = Tint("DangerColor", 0x2A);
        _fold = Tint("TextFaintColor", 0x18);
    }

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext dc)
    {
        if (Rows.Length == 0 || !textView.VisualLinesValid) return;
        foreach (var line in textView.VisualLines)
        {
            int n = line.FirstDocumentLine.LineNumber - 1;
            if (n < 0 || n >= Rows.Length) continue;
            var brush = Rows[n] switch
            {
                DiffRowKind.Added => _added,
                DiffRowKind.Removed => _removed,
                DiffRowKind.Fold => _fold,
                _ => null,
            };
            if (brush is null) continue;
            double y = line.VisualTop - textView.ScrollOffset.Y;
            dc.DrawRectangle(brush, null, new Rect(0, y, textView.ActualWidth, line.Height));
        }
    }

    private static Brush Tint(string colorKey, byte alpha)
    {
        var c = Application.Current.TryFindResource(colorKey) is Color found ? found : Colors.Gray;
        var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }
}

/// <summary>Dims unchanged and folded diff rows so the changed lines stand out.</summary>
public sealed class DiffDimmer : DocumentColorizingTransformer
{
    public DiffRowKind[] Rows { get; set; } = [];

    protected override void ColorizeLine(DocumentLine line)
    {
        int n = line.LineNumber - 1;
        if (n >= Rows.Length || Rows[n] is DiffRowKind.Added or DiffRowKind.Removed || line.Length == 0) return;
        if (Application.Current.TryFindResource(Rows[n] == DiffRowKind.Fold ? "TextFaint" : "TextDim") is not Brush brush) return;
        ChangeLinePart(line.Offset, line.EndOffset, e => e.TextRunProperties.SetForegroundBrush(brush));
    }
}
