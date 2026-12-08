using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace BadVault.Controls;

/// <summary>What a panel header asks of whoever arranges the panels (the main window's dock manager).</summary>
public interface IPanelDockHost
{
    /// <summary>The ⋯ menu (move left / right, pop out, hide).</summary>
    void ShowPanelMenu(string panelId, FrameworkElement placementTarget);

    /// <summary>The header was dragged past the drag threshold.</summary>
    void BeginPanelDrag(string panelId, PanelHeader header);

    /// <summary>The ✕ on a popped-out panel.</summary>
    void ClosePanel(string panelId);
}

/// <summary>
/// The title row of every side panel: "MUSIC" on the left, the panel's own buttons (its Content), then ⋯.
/// Drag the empty part of it to move the panel to the other side or out into its own window.
/// </summary>
public class PanelHeader : ContentControl
{
    /// <summary>Set once by the main window. Static because there is one main window and panels can live in other windows.</summary>
    public static IPanelDockHost? Host { get; set; }

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(PanelHeader), new PropertyMetadata(""));

    public static readonly DependencyProperty PanelIdProperty = DependencyProperty.Register(
        nameof(PanelId), typeof(string), typeof(PanelHeader), new PropertyMetadata(""));

    /// <summary>True while the panel sits in its own window: shows the ✕ button.</summary>
    public static readonly DependencyProperty IsFloatingProperty = DependencyProperty.RegisterAttached(
        "IsFloating", typeof(bool), typeof(PanelHeader), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string PanelId { get => (string)GetValue(PanelIdProperty); set => SetValue(PanelIdProperty, value); }
    public static bool GetIsFloating(DependencyObject d) => (bool)d.GetValue(IsFloatingProperty);
    public static void SetIsFloating(DependencyObject d, bool value) => d.SetValue(IsFloatingProperty, value);

    private Point? _pressedAt;

    static PanelHeader()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(PanelHeader), new FrameworkPropertyMetadata(typeof(PanelHeader)));
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("PART_More") is ButtonBase more)
            more.Click += (_, _) => Host?.ShowPanelMenu(PanelId, more);
        if (GetTemplateChild("PART_Close") is ButtonBase close)
            close.Click += (_, _) => Host?.ClosePanel(PanelId);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        // Only the empty part of the header drags; its buttons keep their clicks.
        if (IsOnButton(e.OriginalSource as DependencyObject)) return;
        _pressedAt = e.GetPosition(this);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_pressedAt is not { } start || e.LeftButton != MouseButtonState.Pressed) { _pressedAt = null; return; }
        var now = e.GetPosition(this);
        if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance * 2
            && Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
        _pressedAt = null;
        Host?.BeginPanelDrag(PanelId, this);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _pressedAt = null;
    }

    private bool IsOnButton(DependencyObject? d)
    {
        for (; d is not null && d != this;
             d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ButtonBase or TextBoxBase) return true;
        return false;
    }
}
