using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BadVault.Controls;
using BadVault.Services;
using Microsoft.Win32;

namespace BadVault.Views;

/// <summary>Edits a copy of the settings and copies it back only on Save, so Cancel really cancels.</summary>
public partial class SettingsWindow : Window
{
    private readonly AppSettings _target;
    private readonly AppSettings _draft;
    private readonly ObservableCollection<string> _leftAlone;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _target = settings;
        _draft = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings, AppSettings.JsonOptions), AppSettings.JsonOptions)!;
        DataContext = _draft;
        LoadAppearance();
        Sections.ItemsSource = new Section[]
        {
            new("Appearance", Icons.Theme), new("Editor", Icons.Edit), new("Files", Icons.Save), new("Notes", Icons.Note), new("Music", Icons.Music),
        };
        LeftAloneList.ItemsSource = _leftAlone = new(_draft.MusicLeftAlone);
        Sections.SelectedIndex = 0;
        // Theme changes preview live; anything but Save puts the old look back.
        Closed += (_, _) =>
        {
            if (DialogResult != true) ThemeService.Apply(_target.Theme, _target.AccentOverride);
        };
    }

    // ------------------------------------------------------------------ sections and search

    /// <summary>A page: the StackPanel in Pages whose Tag is the title.</summary>
    public sealed record Section(string Title, string Icon);

    private void OnSection(object sender, SelectionChangedEventArgs e)
    {
        if (Sections.SelectedItem is null) return; // searching
        Search.Text = "";
        ShowRows();
    }

    private void OnSearch(object sender, TextChangedEventArgs e)
    {
        // A search looks in every section, so none is selected; clearing it goes back to the last one.
        if (Search.Text.Trim().Length > 0)
        {
            if (Sections.SelectedItem is Section s) _lastSection = s;
            Sections.SelectedItem = null;
        }
        else Sections.SelectedItem ??= _lastSection;
        ShowRows();
    }

    private Section? _lastSection;

    /// <summary>Shows the selected section, or everything that matches the search.</summary>
    private void ShowRows()
    {
        var words = Search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool searching = words.Length > 0;
        string? open = (Sections.SelectedItem as Section)?.Title;
        bool any = false;
        static Visibility Show(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;

        foreach (var page in Pages.Children.OfType<StackPanel>())
        {
            string title = (string)page.Tag;
            bool pageHas = false;
            TextBlock? cardTitle = null;
            foreach (UIElement child in page.Children)
            {
                if (child is Border { Child: StackPanel rows } card)
                {
                    bool cardHas = false;
                    foreach (var row in rows.Children.OfType<SettingRow>())
                    {
                        bool match = !searching || row.Matches(words, $"{title} {cardTitle?.Text}");
                        row.Visibility = Show(match);
                        row.HasLine = cardHas;
                        cardHas |= match;
                    }
                    card.Visibility = Show(cardHas);
                    if (cardTitle is not null) cardTitle.Visibility = card.Visibility;
                    cardTitle = null;
                    pageHas |= cardHas;
                }
                else if (child is TextBlock { Tag: "note" } note) note.Visibility = Show(!searching);
                else if (child is TextBlock text && text.Style == FindResource("CardTitle")) cardTitle = text;
            }
            page.Visibility = Show(searching ? pageHas : title == open);
            page.Margin = new Thickness(0, 0, 0, searching ? 28 : 0);
            any |= searching && pageHas;
        }
        NothingFound.Text = $"No setting matches “{Search.Text.Trim()}”.";
        NothingFound.Visibility = Show(searching && !any);
        Scroller.ScrollToTop();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Search.Focus();
            Search.SelectAll();
        }
        else if (Search.IsKeyboardFocused && e.Key == Key.Escape && Search.Text.Length > 0) Search.Text = "";
        else if (!Search.IsKeyboardFocused || e.Key != Key.Enter) return; // Enter in the search box must not save and close
        e.Handled = true;
    }

    // ------------------------------------------------------------------ appearance

    public sealed record ThemeCard(string Name, string? Description, Brush Bg, Brush Edge, Brush Text, Brush Accent,
                                   Brush Syntax1, Brush Syntax2, Brush Syntax3);

    public sealed record AccentSwatch(string Name, string? Hex, Brush Brush, string Label, double RingThickness);

    private static readonly (string Name, string Hex)[] AccentPresets =
    [
        ("Violet", "#A78BFA"), ("Pink", "#F472B6"), ("Coral", "#F87171"), ("Orange", "#FB923C"),
        ("Gold", "#FBBF24"), ("Green", "#4ADE80"), ("Teal", "#2DD4BF"), ("Blue", "#60A5FA"),
    ];

    private bool _loading;

    private void LoadAppearance()
    {
        _loading = true;
        ThemeService.LoadCatalog();
        ShowCurrentTheme();
        AccentHex.Text = _draft.AccentOverride ?? "";
        RefreshAccents();
        RefreshHint();
        _loading = false;
    }

    private void RefreshAccents()
    {
        var current = _draft.AccentOverride;
        var swatches = new List<AccentSwatch>
        {
            // "Theme default": the theme's own accent, marked with a small "A".
            new("Theme default", null, ThemeDefaultAccent(), current is null ? "" : "A", current is null ? 2 : 0),
        };
        foreach (var (name, hex) in AccentPresets)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            swatches.Add(new AccentSwatch(name, hex, brush, "", string.Equals(current, hex, StringComparison.OrdinalIgnoreCase) ? 2 : 0));
        }
        AccentList.ItemsSource = swatches;
    }

    private Brush ThemeDefaultAccent()
    {
        try
        {
            var b = new SolidColorBrush(ThemeService.ToColor(ThemeResolver.Resolve(ThemeService.All.ToList(), _draft.Theme)["Accent"]));
            b.Freeze();
            return b;
        }
        catch (Exception) { return ThemeService.Brush("Accent"); }
    }

    private void RefreshHint()
    {
        var lines = new List<string>
        {
            $"Custom themes: drop a .json file in {ThemeService.CustomFolder}. It can start with \"base\": \"Night\" and list only what's different.",
        };
        lines.AddRange(ThemeService.LoadErrors.Select(e => "⚠ " + e));
        ThemeHint.Text = string.Join("\n", lines);
    }

    /// <summary>The small card for the theme being edited (the browser has the full list).</summary>
    private void ShowCurrentTheme()
    {
        try
        {
            var t = ThemeResolver.Resolve(ThemeService.All.ToList(), _draft.Theme);
            Brush B(Rgba c) { var b = new SolidColorBrush(ThemeService.ToColor(c)); b.Freeze(); return b; }
            Rgba S(string key, string ui) => t.Syntax.TryGetValue(key, out var c) ? c : t[ui];
            CurrentTheme.DataContext = new ThemeCard(t.Name, t.Description, B(t["Bg2"]), B(t["Border"]), B(t["TextDim"]), B(t["Accent"]),
                B(S("Keyword", "Accent")), B(S("String", "Success")), B(S("Function", "Accent2")));
        }
        catch (Exception) { CurrentTheme.DataContext = null; }
    }

    private void OnBrowseThemes(object sender, RoutedEventArgs e)
    {
        // Favourites are edited on the draft, so Cancel in Settings forgets them too.
        var chosen = ThemeBrowserWindow.Browse(this, _draft.Theme, _draft.AccentOverride, _draft.FavoriteThemes);
        if (chosen is null) return;   // the browser already put the draft theme back
        _draft.Theme = chosen;
        PreviewAppearance();
        ShowCurrentTheme();
    }

    private void OnAccentPicked(object sender, RoutedEventArgs e)
    {
        _draft.AccentOverride = (sender as FrameworkElement)?.Tag as string;
        _loading = true;
        AccentHex.Text = _draft.AccentOverride ?? "";
        _loading = false;
        PreviewAppearance();
    }

    private void OnAccentTyped(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        string text = AccentHex.Text.Trim();
        if (text.Length == 0) _draft.AccentOverride = null;
        else if (Rgba.TryParse(text, out _)) _draft.AccentOverride = text;
        else return;   // half-typed: wait for a valid colour
        PreviewAppearance();
    }

    private void PreviewAppearance()
    {
        ThemeService.Apply(_draft.Theme, _draft.AccentOverride);
        RefreshAccents();
    }

    // ------------------------------------------------------------------ music

    private void OnAddLeftAlone(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Choose a folder to leave alone", InitialDirectory = _target.MusicFolders.FirstOrDefault() };
        if (dlg.ShowDialog(this) != true) return;
        var now = LeftAlone.With(_leftAlone.ToList(), dlg.FolderName);
        _leftAlone.Clear();
        foreach (var f in now) _leftAlone.Add(f);
    }

    private void OnRemoveLeftAlone(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is string folder) _leftAlone.Remove(folder);
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        _draft.MusicLeftAlone = _leftAlone.ToList();
        foreach (var prop in typeof(AppSettings).GetProperties().Where(p => p.CanWrite))
            prop.SetValue(_target, prop.GetValue(_draft));
        DialogResult = true;
    }

    /// <summary>
    /// The theme ListBox (and text boxes) have scrollers of their own that swallow the wheel even
    /// with nothing to scroll, so the wheel did nothing over most of the page. Scroll the page instead.
    /// </summary>
    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - e.Delta * 0.6);   // ~72 px per notch
        e.Handled = true;
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
