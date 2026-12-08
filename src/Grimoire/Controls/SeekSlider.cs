using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Grimoire.Controls;

/// <summary>
/// A Slider that tells the view model when the user is holding it, so the
/// playback timer doesn't yank the thumb out from under the mouse.
/// </summary>
public class SeekSlider : Slider
{
    public static readonly DependencyProperty IsUserSeekingProperty = DependencyProperty.Register(
        nameof(IsUserSeeking), typeof(bool), typeof(SeekSlider),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public bool IsUserSeeking
    {
        get => (bool)GetValue(IsUserSeekingProperty);
        set => SetValue(IsUserSeekingProperty, value);
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        IsUserSeeking = true;
        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        IsUserSeeking = false;
    }

    protected override void OnThumbDragCompleted(DragCompletedEventArgs e)
    {
        base.OnThumbDragCompleted(e);
        IsUserSeeking = false;
    }
}
