using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace BadVault.Controls;

/// <summary>
/// Draws a video at its own shape on black, as wide as there is room, with its subtitles on top. Tells how many real pixels
/// the picture gets.
/// </summary>
public sealed class VideoScreen : FrameworkElement
{
    public static readonly DependencyProperty PictureProperty = DependencyProperty.Register(nameof(Picture), typeof(ImageSource), typeof(VideoScreen),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PictureWidthProperty = DependencyProperty.Register(nameof(PictureWidth), typeof(double), typeof(VideoScreen),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PictureHeightProperty = DependencyProperty.Register(nameof(PictureHeight), typeof(double), typeof(VideoScreen),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(VideoScreen),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SubtitleItalicProperty = DependencyProperty.Register(nameof(SubtitleItalic), typeof(bool), typeof(VideoScreen),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SubtitleSizeProperty = DependencyProperty.Register(nameof(SubtitleSize), typeof(double), typeof(VideoScreen),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SubtitleLiftProperty = DependencyProperty.Register(nameof(SubtitleLift), typeof(double), typeof(VideoScreen),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The line to show now; null for none.</summary>
    public string? Subtitle { get => (string?)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
    public bool SubtitleItalic { get => (bool)GetValue(SubtitleItalicProperty); set => SetValue(SubtitleItalicProperty, value); }
    /// <summary>1 is normal: about a twentieth of the picture's height.</summary>
    public double SubtitleSize { get => (double)GetValue(SubtitleSizeProperty); set => SetValue(SubtitleSizeProperty, value); }
    /// <summary>Keep the subtitles this far above the bottom edge (full screen's controls are there).</summary>
    public double SubtitleLift { get => (double)GetValue(SubtitleLiftProperty); set => SetValue(SubtitleLiftProperty, value); }

    private static readonly Brush SubtitleBox = Freeze(new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)));
    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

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
        var where = new Rect((ActualWidth - width) / 2, (ActualHeight - height) / 2, width, height);
        if (Picture is { } picture && width > 0) dc.DrawImage(picture, where);
        var dpi = VisualTreeHelper.GetDpi(this);
        if (Subtitle is { Length: > 0 } line && width > 40) DrawSubtitle(dc, line, where, dpi);

        var pixels = new Size(width * dpi.DpiScaleX, height * dpi.DpiScaleY);
        if (pixels == _pixels) return;
        _pixels = pixels;
        PixelsChanged?.Invoke(pixels.Width, pixels.Height);
    }

    /// <summary>White on a dark box per line, centred near the bottom of the picture.</summary>
    private void DrawSubtitle(DrawingContext dc, string line, Rect picture, DpiScale dpi)
    {
        double size = Math.Clamp(picture.Height * 0.05 * SubtitleSize, 11, 96);
        var typeface = new Typeface(TextElement.GetFontFamily(this), SubtitleItalic ? FontStyles.Italic : FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var text = new FormattedText(line, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, size, Brushes.White, dpi.PixelsPerDip)
        {
            MaxTextWidth = Math.Max(20, picture.Width * 0.92),
            TextAlignment = TextAlignment.Center,
        };
        double bottom = Math.Min(picture.Bottom - picture.Height * 0.05, ActualHeight - SubtitleLift - size * 0.6);
        var origin = new Point(picture.Left + (picture.Width - text.MaxTextWidth) / 2, bottom - text.Height);
        if (text.BuildHighlightGeometry(origin) is { } boxes)
            dc.DrawGeometry(SubtitleBox, new Pen(SubtitleBox, size * 0.5) { LineJoin = PenLineJoin.Round }, boxes);
        dc.DrawText(text, origin);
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
