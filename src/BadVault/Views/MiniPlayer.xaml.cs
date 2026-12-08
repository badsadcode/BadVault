using System.Windows;
using System.Windows.Controls;

namespace BadVault.Views;

/// <summary>The mini player bar. Narrow windows drop the less important bits first.</summary>
public partial class MiniPlayer : UserControl
{
    public MiniPlayer()
    {
        InitializeComponent();
        SizeChanged += (_, e) => Fit(e.NewSize.Width);
    }

    private void Fit(double width)
    {
        VolumeSlider.Visibility = width < 980 ? Visibility.Collapsed : Visibility.Visible;
        SeekRow.Visibility = width < 760 ? Visibility.Hidden : Visibility.Visible;
        WhoText.Width = width < 900 ? 150 : 230;
        var small = width < 620 ? Visibility.Collapsed : Visibility.Visible;
        ShuffleBtn.Visibility = small;
        RandomBtn.Visibility = small;
    }
}
