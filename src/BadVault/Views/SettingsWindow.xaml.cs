using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BadVault.Services;

namespace BadVault.Views;

/// <summary>Edits a copy of the settings and copies it back only on Save, so Cancel really cancels.</summary>
public partial class SettingsWindow : Window
{
    private readonly AppSettings _target;
    private readonly AppSettings _draft;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _target = settings;
        _draft = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings, AppSettings.JsonOptions), AppSettings.JsonOptions)!;
        DataContext = _draft;
        LoadAppearance();
        // Theme changes preview live; anything but Save puts the old look back.
        Closed += (_, _) =>
        {
            if (DialogResult != true) ThemeService.Apply(_target.Theme, _target.AccentOverride);
        };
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

    private void OnSave(object sender, RoutedEventArgs e)
    {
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
