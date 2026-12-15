using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BadVault.ViewModels;

namespace BadVault.Views;

/// <summary>Equalizer and loudness levelling (inside the Music panel's popup).</summary>
public partial class SoundSettings : UserControl
{
    public SoundSettings() => InitializeComponent();

    private SoundViewModel? Vm => DataContext as SoundViewModel;

    private void OnPreset(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { DataContext: EqPresetViewModel preset } button) return;
        Vm?.UsePreset(preset);
        // The click checked the button itself; hand it back to the binding, which knows what the sliders match.
        button.GetBindingExpression(ToggleButton.IsCheckedProperty)?.UpdateTarget();
    }

    private void OnDeletePreset(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is EqPresetViewModel preset) Vm?.DeletePreset(preset);
    }

    private void OnResetBand(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is EqBandViewModel band) band.Gain = 0;
        e.Handled = true;
    }

    private void OnPresetNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        Vm?.SavePreset();
        e.Handled = true;
    }
}
