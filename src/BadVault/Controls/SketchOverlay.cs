using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using BadVault.Services.Sketch;

namespace BadVault.Controls;

/// <summary>
/// On top of the Sketchpad's ink: the shape being drawn, and the words of texts the lasso has picked (Windows shows a picked
/// line hollow, and for a text that's only the box around it).
/// </summary>
public sealed class SketchOverlay : FrameworkElement
{
    private Stroke? _preview;
    private StrokeCollection? _picked;

    public SketchOverlay() => IsHitTestVisible = false;

    /// <summary>A shape on its way: not on the paper yet.</summary>
    public Stroke? Preview
    {
        get => _preview;
        set { if (value is null && _preview is null) return; _preview = value; InvalidateVisual(); }
    }

    /// <summary>What the lasso has picked. Set it again when it moved or got another colour.</summary>
    public StrokeCollection? Picked
    {
        get => _picked;
        set { _picked = value; InvalidateVisual(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        foreach (var text in _picked?.OfType<SketchText>() ?? []) text.Draw(dc);
        _preview?.Draw(dc);
    }
}
