using System.Windows;
using System.Windows.Input;

namespace BadVault.Views;

/// <summary>Small dark dialog used for prompts and confirmations. Use it through <see cref="Dialogs"/>.</summary>
public partial class DialogWindow : Window
{
    /// <summary>"primary", "secondary", "tertiary" or null (closed).</summary>
    public string? Choice { get; private set; }

    public DialogWindow() => InitializeComponent();

    public string InputText => Input.Text;

    public void Setup(string title, string message, string primary, string secondary, string? tertiary = null, string? input = null)
    {
        TitleText.Text = title;
        MessageText.Text = message;
        PrimaryButton.Content = primary;
        SecondaryButton.Content = secondary;
        if (tertiary is not null)
        {
            TertiaryButton.Content = tertiary;
            TertiaryButton.Visibility = Visibility.Visible;
        }
        if (input is not null)
        {
            Input.Text = input;
            Input.Visibility = Visibility.Visible;
            Loaded += (_, _) =>
            {
                Input.Focus();
                // Select the name without extension, like Explorer does.
                int dot = input.LastIndexOf('.');
                Input.Select(0, dot > 0 ? dot : input.Length);
            };
        }
        else Loaded += (_, _) => PrimaryButton.Focus();
    }

    private void OnPrimary(object sender, RoutedEventArgs e) { Choice = "primary"; DialogResult = true; }
    private void OnSecondary(object sender, RoutedEventArgs e) { Choice = "secondary"; DialogResult = false; }
    private void OnTertiary(object sender, RoutedEventArgs e) { Choice = "tertiary"; DialogResult = false; }
    private void OnDrag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }
}

/// <summary>The one place view models go to ask the user something.</summary>
public static class Dialogs
{
    private static Window? Owner => Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;

    public static string? Prompt(string title, string message, string initial = "")
    {
        var dlg = new DialogWindow { Owner = Owner };
        dlg.Setup(title, message, "OK", "Cancel", input: initial);
        return dlg.ShowDialog() == true ? dlg.InputText.Trim() : null;
    }

    public static bool Confirm(string title, string message, string yes = "Yes", string no = "Cancel")
    {
        var dlg = new DialogWindow { Owner = Owner };
        dlg.Setup(title, message, yes, no);
        return dlg.ShowDialog() == true;
    }

    /// <summary>true = save, false = don't save, null = cancel.</summary>
    public static bool? AskSave(string what)
    {
        var dlg = new DialogWindow { Owner = Owner };
        dlg.Setup("Unsaved changes", $"Save changes to {what}?", "Save", "Cancel", tertiary: "Don't save");
        dlg.ShowDialog();
        return dlg.Choice switch { "primary" => true, "tertiary" => false, _ => null };
    }

    public static void ShowHistory(ViewModels.DocumentViewModel doc)
    {
        var dlg = new HistoryWindow(doc) { Owner = Owner };
        dlg.ShowDialog();
    }

    public static bool ShowSettings(Services.AppSettings settings)
    {
        var dlg = new SettingsWindow(settings) { Owner = Owner };
        return dlg.ShowDialog() == true;
    }

    /// <summary>The Theme Browser. Returns the chosen theme, or null if cancelled (old theme restored).</summary>
    public static string? BrowseThemes(string currentTheme, string? accentOverride, List<string> favourites) =>
        ThemeBrowserWindow.Browse(Owner, currentTheme, accentOverride, favourites);
}
