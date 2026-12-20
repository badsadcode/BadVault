using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BadVault.Controls;

/// <summary>Draws a video at its own shape on black, as wide as there is room. Tells how many real pixels the picture gets.</summary>
public sealed class VideoScreen : FrameworkElement
{
    public static readonly DependencyProperty PictureProperty = DependencyProperty.Register(nameof(Picture), typeof(ImageSource), typeof(VideoScreen),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PictureWidthProperty = DependencyProperty.Register(nameof(PictureWidth), typeof(double), typeof(VideoScreen),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PictureHeightProperty = DependencyProperty.Register(nameof(PictureHeight), typeof(double), typeof(VideoScreen),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public ImageSource? Picture { get => (ImageSource?)GetValue(PictureProperty); set => SetValue(PictureProperty, value); }
    /// <summary>The video's own size; before that's known the screen is 16:9.</summary>
    public double PictureWidth { get => (double)GetValue(PictureWidthProperty); set => SetValue(PictureWidthProperty, value); }
    public double PictureHeight { get => (double)GetValue(PictureHeightProperty); set => SetValue(PictureHeightProperty, value); }

    /// <summary>The picture's size in real pixels changed.</summary>
    public event Action<double, double>? PixelsChanged;
    private Size _pixels;

    private double Shape => PictureWidth > 0 && PictureHeight > 0 ? PictureHeight / PictureWidth : 9.0 / 16;

    protected override Size MeasureOverride(Size room)
    {
        double width = double.IsInfinity(room.Width) ? 320 : room.Width;
        return new Size(width, Math.Min(room.Height, width * Shape));
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Black, null, new Rect(RenderSize));
        double width = Math.Min(ActualWidth, ActualHeight / Shape), height = width * Shape;
        if (Picture is { } picture && width > 0)
            dc.DrawImage(picture, new Rect((ActualWidth - width) / 2, (ActualHeight - height) / 2, width, height));

        var dpi = VisualTreeHelper.GetDpi(this);
        var pixels = new Size(width * dpi.DpiScaleX, height * dpi.DpiScaleY);
        if (pixels == _pixels) return;
        _pixels = pixels;
        PixelsChanged?.Invoke(pixels.Width, pixels.Height);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateVisual();
    }
}

/// <summary>
/// Stacks its children from the top. The first (the picture) gets the height the ones in the middle (the controls) leave,
/// so they're always right under it; the last gets whatever is left below, which may be nothing.
/// </summary>
public sealed class ScreenAndControls : Panel
{
    private double _lastHeight;

    protected override Size MeasureOverride(Size room)
    {
        int n = InternalChildren.Count;
        if (n == 0) return new Size();
        double middle = 0;
        for (int i = 1; i < n - 1; i++)
        {
            InternalChildren[i].Measure(new Size(room.Width, double.PositiveInfinity));
            middle += InternalChildren[i].DesiredSize.Height;
        }
        var first = InternalChildren[0];
        first.Measure(new Size(room.Width, Math.Max(0, room.Height - middle)));
        _lastHeight = double.IsInfinity(room.Height) ? double.PositiveInfinity : Math.Max(0, room.Height - middle - first.DesiredSize.Height);
        if (n > 1) InternalChildren[n - 1].Measure(new Size(room.Width, _lastHeight));
        double width = InternalChildren.Cast<UIElement>().Max(c => c.DesiredSize.Width);
        double height = middle + first.DesiredSize.Height + (n > 1 ? InternalChildren[n - 1].DesiredSize.Height : 0);
        return new Size(Math.Min(width, room.Width), double.IsInfinity(room.Height) ? height : room.Height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        double top = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            bool last = i == InternalChildren.Count - 1 && i > 0;
            double height = last ? Math.Max(0, size.Height - top) : child.DesiredSize.Height;
            child.Arrange(new Rect(0, top, size.Width, height));
            top += height;
        }
        return size;
    }
}
