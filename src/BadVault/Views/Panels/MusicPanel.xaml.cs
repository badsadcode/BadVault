using System.Windows;
using System.Windows.Input;
using BadVault.ViewModels;

namespace BadVault.Views.Panels;

public partial class MusicPanel : PanelBase
{
    public MusicPanel() => InitializeComponent();

    private void OnTrackDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is TrackViewModel t) Vm?.Music.PlayTrack(t);
    }

    private void OnTrackKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && TrackList.SelectedItem is TrackViewModel t) { Vm?.Music.PlayTrack(t); e.Handled = true; }
    }
}
