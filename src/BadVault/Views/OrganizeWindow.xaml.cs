using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BadVault.Services;
using BadVault.ViewModels;

namespace BadVault.Views;

/// <summary>The organizer's window. It only plans; <see cref="MusicViewModel.OrganizeAsync"/> moves the files.</summary>
public partial class OrganizeWindow : Window
{
    private sealed record FieldButton(string Text, string Hint);

    public OrganizeWindow(OrganizeViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        FieldList.ItemsSource = NamePattern.Fields.Select(f => new FieldButton($"{{{f.Field}}}", f.Hint)).ToList();
        Loaded += (_, _) => { PatternBox.Focus(); PatternBox.CaretIndex = PatternBox.Text.Length; };
    }

    /// <summary>Show the organizer. True if the user wants the plan on screen carried out.</summary>
    public static bool Ask(OrganizeViewModel vm)
    {
        var owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;
        return new OrganizeWindow(vm) { Owner = owner }.ShowDialog() == true;
    }

    private void OnApply(object sender, RoutedEventArgs e) => DialogResult = true;
    private void OnDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }

    /// <summary>Put a field where the caret is.</summary>
    private void OnField(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FieldButton f) return;
        PatternBox.SelectedText = f.Text;
        PatternBox.CaretIndex = PatternBox.SelectionStart + f.Text.Length;
        PatternBox.Focus();
    }

    private void OnExamples(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = ExamplesButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (name, pattern) in OrganizeViewModel.Examples)
        {
            var item = new MenuItem { Header = name };
            item.Click += (_, _) => PatternBox.Text = pattern;
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}
