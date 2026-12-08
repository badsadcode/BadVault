using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using Grimoire.Services;

namespace Grimoire.Views;

/// <summary>Edits a copy of the settings and copies it back only on Save, so Cancel really cancels.</summary>
public partial class SettingsWindow : Window
{
    private readonly AppSettings _target;
    private readonly AppSettings _draft;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _target = settings;
        _draft = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        DataContext = _draft;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        foreach (var prop in typeof(AppSettings).GetProperties().Where(p => p.CanWrite))
            prop.SetValue(_target, prop.GetValue(_draft));
        DialogResult = true;
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
