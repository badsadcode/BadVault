using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BadVault.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BadVault.Views;

/// <summary>
/// Browse every theme as a miniature BadVault. Picking one previews it across the whole app;
/// "Use theme" / Enter keeps it, Cancel / Esc puts the old one back. Stars pin favourites to the top.
/// The caller saves the result (see <see cref="Browse"/>).
/// </summary>
public partial class ThemeBrowserWindow : Window
{
    private readonly string _original;
    private readonly string? _accent;
    private readonly List<string> _favourites;
    private readonly List<ThemeCard> _cards = [];
    private ThemeKind _kind = ThemeKind.All;
    private bool _loading;

    /// <summary>The theme to keep, once the window closed with "Use theme".</summary>
    public string? Chosen { get; private set; }

    /// <summary>
    /// Show the browser. Returns the chosen theme name, or null if cancelled (the old theme is then
    /// re-applied). <paramref name="favourites"/> is edited in place; the caller saves it either way.
    /// </summary>
    public static string? Browse(Window? owner, string currentTheme, string? accentOverride, List<string> favourites)
    {
        var window = new ThemeBrowserWindow(currentTheme, accentOverride, favourites);
        if (owner is { IsVisible: true }) window.Owner = owner;
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return window.ShowDialog() == true ? window.Chosen : null;
    }

    /// <summary>Use <see cref="Browse"/>; this is internal for the smoke test, which shows it modelessly.</summary>
    internal ThemeBrowserWindow(string currentTheme, string? accentOverride, List<string> favourites)
    {
        InitializeComponent();
        _original = currentTheme;
        _accent = accentOverride;
        _favourites = favourites;
        LoadCards();
        Refresh(select: currentTheme);

        // After the first render: focusing in Loaded is undone when the window activates, and the
        // arrow keys then scrolled the list instead of moving between themes.
        ContentRendered += (_, _) => FocusSelected();
        Closed += (_, _) => { if (DialogResult != true) ThemeService.Apply(_original, _accent); };
        // Type anywhere to search.
        PreviewTextInput += (_, e) =>
        {
            if (Search.IsKeyboardFocusWithin || string.IsNullOrWhiteSpace(e.Text) || char.IsControl(e.Text[0])) return;
            Search.Focus();
            Search.Text += e.Text;
            Search.CaretIndex = Search.Text.Length;
            e.Handled = true;
        };
    }

    private void LoadCards()
    {
        ThemeService.LoadCatalog();
        var all = ThemeService.All.ToList();
        foreach (var file in all)
        {
            try { _cards.Add(new ThemeCard(ThemeResolver.Resolve(all, file.Name), ThemeService.IsBuiltIn(file.Name), _favourites)); }
            catch (Exception) { /* a broken custom theme: Settings lists the error */ }
        }
    }

    /// <summary>Re-run search and filter. Keeps the selection (and so the live preview) if it's still listed.</summary>
    private void Refresh(string? select = null)
    {
        select ??= (List.SelectedItem as ThemeCard)?.Name;
        var visible = ThemeFilter.Apply(_cards.Select(c => c.Entry), Search.Text, _kind, _favourites)
            .Select(e => _cards.First(c => c.Name == e.Name))
            .ToList();
        _loading = true;
        List.ItemsSource = visible;
        List.SelectedItem = visible.FirstOrDefault(c => c.Name.Equals(select, StringComparison.OrdinalIgnoreCase));
        _loading = false;
        Count.Text = visible.Count == _cards.Count ? $"{_cards.Count} themes" : $"{visible.Count} of {_cards.Count} themes";
        Empty.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowDetail(List.SelectedItem as ThemeCard ?? _cards.FirstOrDefault(c => c.Name.Equals(ThemeService.Current.Name, StringComparison.OrdinalIgnoreCase)));
    }

    private void ShowDetail(ThemeCard? card)
    {
        DetailName.Text = card?.Name ?? "";
        DetailText.Text = card?.Description ?? card?.KindLabel ?? "";
        UseButton.IsEnabled = List.SelectedItem is ThemeCard;
    }

    private void FocusSelected()
    {
        if (List.SelectedItem is null) { Search.Focus(); return; }
        List.ScrollIntoView(List.SelectedItem);
        List.UpdateLayout();
        (List.ItemContainerGenerator.ContainerFromItem(List.SelectedItem) as ListBoxItem)?.Focus();
    }

    // ------------------------------------------------------------------ events

    private void OnPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || List.SelectedItem is not ThemeCard card) { ShowDetail(List.SelectedItem as ThemeCard); return; }
        ThemeService.Apply(card.Name, _accent);   // live preview across the app
        ShowDetail(card);
    }

    private void OnSearch(object sender, TextChangedEventArgs e) => Refresh();

    /// <summary>Down arrow from the search box goes into the list.</summary>
    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Down || List.Items.Count == 0) return;
        if (List.SelectedItem is null) List.SelectedIndex = 0;
        FocusSelected();
        e.Handled = true;
    }

    private void OnKind(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string tag && Enum.TryParse<ThemeKind>(tag, out var kind))
        {
            _kind = kind;
            if (IsLoaded) Refresh();
        }
    }

    private void OnStar(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ThemeCard card) return;
        card.IsFavourite = ThemeFilter.ToggleFavourite(_favourites, card.Name);
        // In "All" the order catches up next time; only the Favourites view must drop it now.
        if (_kind == ThemeKind.Favourites) Refresh();
        e.Handled = true;
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as DependencyObject) is { } d && ItemsControl.ContainerFromElement(List, d) is ListBoxItem) OnUse(sender, e);
    }

    private void OnUse(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not ThemeCard card) return;
        Chosen = card.Name;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnFolder(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ThemeService.CustomFolder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ThemeService.CustomFolder}\"") { UseShellExecute = true });
    }

    /// <summary>Same wheel step as Settings (pixel scrolling's default step felt sluggish).</summary>
    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (FindScroller(List) is not { } scroller) return;
        scroller.ScrollToVerticalOffset(scroller.VerticalOffset - e.Delta * 0.6);
        e.Handled = true;
    }

    private static ScrollViewer? FindScroller(DependencyObject d)
    {
        if (d is ScrollViewer s) return s;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindScroller(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    // ------------------------------------------------------------------ card

    /// <summary>A theme's colours as frozen brushes, for the miniature preview.</summary>
    public sealed partial class ThemeCard : ObservableObject
    {
        public ThemeEntry Entry { get; }
        public string Name => Entry.Name;
        public string? Description => Entry.Description;
        public string KindLabel => $"{(Entry.IsDark ? "Dark" : "Light")} · {(Entry.IsBuiltIn ? "Built-in" : "Custom")}";

        [ObservableProperty] private bool _isFavourite;

        public Brush Bg0 { get; } public Brush Bg1 { get; } public Brush Bg2 { get; } public Brush Bg3 { get; }
        public Brush Edge { get; } public Brush Text { get; } public Brush Dim { get; } public Brush Faint { get; }
        public Brush Accent { get; } public Brush OnAccent { get; } public Brush Accent2 { get; } public Brush Accent2Soft { get; }
        public Brush Success { get; } public Brush Warning { get; } public Brush Danger { get; }
        public Brush Heading { get; } public Brush Link { get; } public Brush Hashtag { get; }
        public Brush Keyword { get; } public Brush Function { get; } public Brush String { get; } public Brush Comment { get; } public Brush Punct { get; }

        public ThemeCard(ResolvedTheme t, bool builtIn, IEnumerable<string> favourites)
        {
            Entry = new ThemeEntry(t.Name, t.IsDark, builtIn, t.Description);
            _isFavourite = favourites.Contains(t.Name, StringComparer.OrdinalIgnoreCase);

            Brush B(Rgba c) { var b = new SolidColorBrush(ThemeService.ToColor(c)); b.Freeze(); return b; }
            Rgba Ui(string key, string fallback) => t.Ui.TryGetValue(key, out var c) ? c : t[fallback];
            Rgba Syn(string key, string fallbackUi) => t.Syntax.TryGetValue(key, out var c) ? c : t[fallbackUi];

            Bg0 = B(t["Bg0"]); Bg1 = B(t["Bg1"]); Bg2 = B(t["Bg2"]); Bg3 = B(t["Bg3"]);
            Edge = B(t["Border"]); Text = B(t["Text"]); Dim = B(t["TextDim"]); Faint = B(t["TextFaint"]);
            Accent = B(t["Accent"]); OnAccent = B(Ui("OnAccent", "Bg0")); Accent2 = B(t["Accent2"]);
            Accent2Soft = B(t["Accent2"].WithAlpha(t.IsDark ? (byte)0x22 : (byte)0x1C));
            Success = B(t["Success"]); Warning = B(t["Warning"]); Danger = B(t["Danger"]);
            Heading = B(Syn("Heading1", "Accent")); Link = B(Syn("Link", "Accent2")); Hashtag = B(Syn("Hashtag", "Accent"));
            Keyword = B(Syn("Keyword", "Accent")); Function = B(Syn("Function", "Accent2")); String = B(Syn("String", "Success"));
            Comment = B(Syn("Comment", "TextFaint")); Punct = B(Syn("Punct", "TextDim"));
        }
    }
}
