using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace BadVault.Controls;

/// <summary>Five stars to click. Clicking the current rating again takes it away.</summary>
public sealed class RatingStars : StackPanel
{
    private const string Outline = Icons.Star, Filled = Icons.StarFilled;

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(int), typeof(RatingStars),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((RatingStars)d).Draw(0)));

    public int Value
    {
        get => (int)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public RatingStars()
    {
        Orientation = Orientation.Horizontal;
        Background = Brushes.Transparent; // the gaps count as part of it, so hovering doesn't flicker
        Cursor = Cursors.Hand;
        ToolTip = "Rate this song (click the same star again to clear)";
        for (int i = 1; i <= 5; i++)
        {
            int star = i;
            var t = new TextBlock { FontSize = 14, Padding = new Thickness(0, 2, 5, 2), Background = Brushes.Transparent };
            t.SetResourceReference(StyleProperty, "Icon");
            AutomationProperties.SetName(t, $"{star} of 5 stars");
            t.MouseEnter += (_, _) => Draw(star);
            t.MouseLeftButtonDown += (_, e) =>
            {
                SetCurrentValue(ValueProperty, Value == star ? 0 : star);
                Draw(0);
                e.Handled = true;
            };
            Children.Add(t);
        }
        MouseLeave += (_, _) => Draw(0);
        Draw(0);
    }

    /// <summary>Show the rating, or the one the mouse is offering.</summary>
    private void Draw(int hover)
    {
        int lit = hover > 0 ? hover : Value;
        for (int i = 0; i < Children.Count; i++)
        {
            var t = (TextBlock)Children[i];
            t.Text = i < lit ? Filled : Outline;
            t.SetResourceReference(TextBlock.ForegroundProperty, i < lit ? "Accent" : "TextFaint");
        }
    }
}
