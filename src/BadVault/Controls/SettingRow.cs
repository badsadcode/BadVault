using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace BadVault.Controls;

/// <summary>
/// One setting on a card: its name, a line saying what it does, and the control on the right.
/// With a CheckBox inside, clicking anywhere on the row flips it. The look is in SettingsWindow.xaml.
/// </summary>
public sealed class SettingRow : ContentControl
{
    public static readonly DependencyProperty HeaderProperty =
        DependencyProperty.Register(nameof(Header), typeof(string), typeof(SettingRow), new PropertyMetadata("", (d, _) => ((SettingRow)d).NameContent()));
    public static readonly DependencyProperty HintProperty =
        DependencyProperty.Register(nameof(Hint), typeof(string), typeof(SettingRow), new PropertyMetadata(""));
    public static readonly DependencyProperty HasLineProperty =
        DependencyProperty.Register(nameof(HasLine), typeof(bool), typeof(SettingRow), new PropertyMetadata(true));

    public string Header { get => (string)GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public string Hint { get => (string)GetValue(HintProperty); set => SetValue(HintProperty, value); }

    /// <summary>The thin line above the row; the first visible row of a card has none.</summary>
    public bool HasLine { get => (bool)GetValue(HasLineProperty); set => SetValue(HasLineProperty, value); }

    /// <summary>Other words people may search for.</summary>
    public string Keywords { get; set; } = "";

    public SettingRow() => Focusable = false;

    /// <summary>True when every word is somewhere in the row's texts or its section's title.</summary>
    public bool Matches(IEnumerable<string> words, string section)
    {
        string text = $"{section} {Header} {Hint} {Keywords}";
        return words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        NameContent();
    }

    // The control has no text of its own, so screen readers get the row's name.
    private void NameContent()
    {
        if (Content is DependencyObject d && Header is { Length: > 0 }) AutomationProperties.SetName(d, Header);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (e.Handled || Content is not CheckBox { IsEnabled: true } box) return; // a click on the switch itself is already handled
        box.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, box.IsChecked != true);
        e.Handled = true;
    }
}
