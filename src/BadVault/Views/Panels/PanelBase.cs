using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BadVault.ViewModels;

namespace BadVault.Views.Panels;

/// <summary>
/// Base for the side panels (Explorer, Search, Tags, Music, Video, Outline, Links). Each is created once and moved between
/// the left side, the right side and a pop-out window; its DataContext is always the main view model.
/// </summary>
public class PanelBase : UserControl
{
    protected MainViewModel? Vm => DataContext as MainViewModel;

    protected static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null && d is not T)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    /// <summary>A click on a note link row (Tags, Links) opens the note.</summary>
    protected void OnNoteLinkClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is NoteLink link) Vm?.OpenFile(link.Path);
    }
}
