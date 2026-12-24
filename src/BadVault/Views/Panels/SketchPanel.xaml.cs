using System.Windows;

namespace BadVault.Views.Panels;

/// <summary>The Sketchpad, docked or popped out like the other panels.</summary>
public partial class SketchPanel : PanelBase
{
    public SketchPanel()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (IsVisible && Vm is { } vm) Sketchpad.PanelShown(vm, this); };
    }

    internal SketchPadView? Pad => Host.Content as SketchPadView;

    /// <summary>The pad is here now, or (null) in its own window.</summary>
    internal void Take(SketchPadView? pad)
    {
        if (!ReferenceEquals(Host.Content, pad))
        {
            if (Pad is { } before) before.Left -= BackToNote;
            Host.Content = pad;
            if (pad is not null) pad.Left += BackToNote;
        }
        Elsewhere.Visibility = pad is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BackToNote() => Vm?.ActiveDocument?.Host?.FocusEditor();

    private void OnBringHere(object sender, RoutedEventArgs e) => Sketchpad.Move();
}
