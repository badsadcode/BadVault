using System.IO;
using System.Windows;
using System.Windows.Input;
using BadVault.ViewModels;

namespace BadVault.Views.Panels;

public partial class LinksPanel : PanelBase
{
    public LinksPanel() => InitializeComponent();

    private void OnOutgoingLinkClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is NoteLink link)
            Vm?.OpenNoteLink(Path.GetFileNameWithoutExtension(link.Path));
    }

    /// <summary>ListBoxes inside a ScrollViewer swallow the wheel; pass it to the outer ScrollViewer.</summary>
    private void BubbleWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true;
        var parent = (UIElement)((FrameworkElement)sender).Parent;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = sender });
    }
}
