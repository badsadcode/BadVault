using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BadVault.Services.Sketch;
using BadVault.ViewModels;

namespace BadVault.Views;

/// <summary>
/// What the Sketchpad does with the mouse or pen besides plain drawing, which is the InkCanvas' own work: dragging shapes,
/// straightening a held line, and writing texts. All places are in the paper's own units, however it's scaled.
/// </summary>
public partial class SketchPadView
{
    private void HookShapes()
    {
        Sheet.PreviewMouseLeftButtonDown += OnPaperDown;
        Sheet.PreviewMouseMove += (_, e) => OnPaperMove(e.GetPosition(Sheet), e.LeftButton == MouseButtonState.Pressed);
        Sheet.PreviewMouseLeftButtonUp += OnPaperUp;
        Sheet.LostMouseCapture += (_, e) => { if (e.OriginalSource == Sheet) EndDrag(keep: false); };
        // A real pen doesn't always come through as a mouse while the InkCanvas is drawing with it.
        Sheet.PreviewStylusDown += (_, e) => StartTrail(e.GetPosition(Sheet));
        Sheet.PreviewStylusMove += (_, e) => Trail(e.GetPosition(Sheet));
        _hold.Tick += (_, _) => LookIfHeld();
        Ink.StrokeErasing += (_, e) =>
        {
            if (_vm.Tool != SketchTool.Rub || e.Stroke is not SketchText) return;
            e.Cancel = true; // half a word would only be half a box
            _vm.Hint = "A text can't be rubbed out in part. The eraser (E) takes it away whole.";
        };
        // While something's written, a click anywhere else means it's done; colours and widths are for the text itself.
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (_writing is null || e.OriginalSource is not DependencyObject at || IsIn(at, _writing.Box) || IsIn(at, Swatches) || IsIn(at, CustomButton) || IsIn(at, WidthButtons)) return;
            FinishText();
            if (IsIn(at, Sheet)) e.Handled = true;
        };
    }

    private static bool IsIn(DependencyObject? at, DependencyObject parent)
    {
        for (; at is not null; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
            if (ReferenceEquals(at, parent)) return true;
        return false;
    }

    private static Pt P(Point p) => new(p.X, p.Y);

    // ------------------------------------------------------------------ dragging a shape

    private Pt? _from; // where the drag began; null when there's none
    private Pt _downAt;

    private void OnPaperDown(object sender, MouseButtonEventArgs e)
    {
        var at = e.GetPosition(Sheet);
        _downAt = P(at);
        if (_writing is null) FocusPaper(); // the keys are the pad's now
        if (_vm.Shape is not null)
        {
            e.Handled = true;
            _from = _vm.Snap(P(at));
            Sheet.CaptureMouse();
        }
        else if (_vm.Tool == SketchTool.Text)
        {
            e.Handled = true;
            var old = _vm.TextAt(at);
            var place = _vm.Snap(P(at));
            Write(old?.Box.TopLeft ?? new Point(place.X, place.Y), old);
        }
        else if (_vm.Tool == SketchTool.Eraser) _vm.EraseTextAt(at);
        else StartTrail(at);
    }

    private void OnPaperMove(Point at, bool pressed)
    {
        if (_from is { } from)
        {
            var to = Target(from, P(at));
            Over.Preview = Moved(from, to) ? _vm.ShapeStroke(_vm.Shape!.Value, from, to) : null;
        }
        else if (pressed && _vm.Tool == SketchTool.Eraser) _vm.EraseTextAt(at);
        else if (pressed) Trail(at);
    }

    private Pt Target(Pt from, Pt to)
    {
        to = _vm.Snap(to);
        return Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? Shapes.Straight(_vm.Shape!.Value, from, to) : to;
    }

    private bool Moved(Pt a, Pt b) => a.To(b) > 3 * _vm.PenScale;

    private void OnPaperUp(object sender, MouseButtonEventArgs e)
    {
        var at = e.GetPosition(Sheet);
        if (_from is { } from)
        {
            e.Handled = true;
            var to = Target(from, P(at));
            EndDrag(keep: true);
            if (Moved(from, to) && _vm.Shape is { } shape) _vm.AddShape(shape, from, to);
        }
        else if (_vm.Tool == SketchTool.Lasso && !Moved(_downAt, P(at)))
        {
            // A click picks a text by its words, not only by the edge of its box.
            Dispatcher.BeginInvoke(() =>
            {
                if (Ink.GetSelectedStrokes().Count == 0 && _vm.TextAt(at) is { } text) Ink.Select(new StrokeCollection { text });
            }, DispatcherPriority.Input);
        }
    }

    /// <summary>True when there was a shape on its way.</summary>
    private bool EndDrag(bool keep)
    {
        if (_from is null) return false;
        _from = null;
        Over.Preview = null;
        if (Sheet.IsMouseCaptured) Sheet.ReleaseMouseCapture();
        if (!keep) _vm.Hint = "";
        return true;
    }

    // ------------------------------------------------------------------ hold still to straighten

    private readonly DispatcherTimer _hold = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly List<Pt> _trail = new();
    private Pt _restAt;
    private long _restSince;
    private (ShapeKind Kind, Pt From, Pt To)? _straight;
    private const int HoldMs = 600;

    private void StartTrail(Point at)
    {
        if (_vm.Tool is not (SketchTool.Pen or SketchTool.Highlighter)) return;
        _trail.Clear();
        _straight = null;
        Over.Preview = null;
        _trail.Add(P(at));
        _restAt = P(at);
        _restSince = Environment.TickCount64;
        _hold.Start();
    }

    private void Trail(Point at)
    {
        if (!_hold.IsEnabled) return;
        var p = P(at);
        if (p.To(_trail[^1]) > 0.5) _trail.Add(p);
        if (p.To(_restAt) < 4 * _vm.PenScale) return; // a hand is never quite still
        _restAt = p;
        _restSince = Environment.TickCount64;
        if (_straight is null) return;
        _straight = null; // on it goes
        Over.Preview = null;
    }

    internal void LookIfHeld()
    {
        if (_straight is not null || Environment.TickCount64 - _restSince < HoldMs || Shapes.Recognize(_trail) is not { } meant) return;
        _straight = meant;
        Over.Preview = _vm.ShapeStroke(meant.Kind, meant.From, meant.To);
        _vm.Hint = "Let go to keep it straight. Ctrl+Z then gives back your own line.";
    }

    private void OnStrokeCollected(object sender, InkCanvasStrokeCollectedEventArgs e)
    {
        _hold.Stop();
        Over.Preview = null;
        _vm.Commit();
        if (_straight is { } meant) _vm.Straighten(e.Stroke, meant.Kind, meant.From, meant.To);
        _straight = null;
    }

    // ------------------------------------------------------------------ texts

    private sealed record Writing(TextBox Box, Point At, SketchText? Old)
    {
        public Color Color { get; set; }
        public double Size { get; set; }
    }
    private Writing? _writing;

    /// <summary>The box being written in, if any (for tests).</summary>
    internal TextBox? TextEditor => _writing?.Box;

    /// <summary>A box to write in, on the paper. <paramref name="old"/>: the text that's being changed.</summary>
    internal void Write(Point at, SketchText? old)
    {
        FinishText();
        var box = new TextBox
        {
            Style = new Style(typeof(TextBox)), // not the app's look: it should look like what comes out of it
            FontFamily = new FontFamily("Segoe UI"), FontWeight = FontWeights.SemiBold, AcceptsReturn = true, Padding = new Thickness(0),
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1), MinWidth = 24 * _vm.PenScale, Text = old?.Text ?? "",
        };
        box.SetResourceReference(Control.BorderBrushProperty, "Accent");
        // The box has an edge and a little room inside: the words themselves should stand at the place clicked.
        Canvas.SetLeft(box, at.X - 3);
        Canvas.SetTop(box, at.Y - 1);
        _writing = new Writing(box, at, old) { Color = old?.DrawingAttributes.Color ?? _vm.InkColor, Size = old?.FontSize ?? _vm.TextSize };
        LookOfText();
        _vm.BeginText(old);
        WritingLayer.Children.Add(box);
        _vm.Hint = "Click elsewhere when it's done (or Ctrl+Enter). Esc leaves it.";
        box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
    }

    private void LookOfText()
    {
        if (_writing is not { } w) return;
        w.Box.FontSize = Math.Clamp(w.Size, 1, 2000);
        w.Box.Foreground = w.Box.CaretBrush = new SolidColorBrush(w.Color);
    }

    /// <summary>The words go onto the paper (or not: <paramref name="keep"/>). Nothing happens when nothing is being written.</summary>
    internal void FinishText(bool keep = true)
    {
        if (_writing is not { } w) return;
        _writing = null;
        WritingLayer.Children.Remove(w.Box);
        _vm.EndText(keep ? w.Box.Text : null, w.At, w.Size, w.Color, w.Old);
        _vm.Hint = "";
        Ink.Focus();
    }
}
