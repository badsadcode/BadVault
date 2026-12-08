using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;

namespace BadVault.Services;

/// <summary>
/// Owns the current theme. Applying one swaps a single ResourceDictionary inside the app's resources:
/// every brush referenced with DynamicResource updates instantly, syntax highlighting is regenerated,
/// and <see cref="Changed"/> tells views that hold their own copies (editor, preview, title bar) to refresh.
///
/// Built-in themes are embedded JSON (Themes/Builtin). Custom ones are *.json files in
/// %AppData%\BadVault\themes; they can name a built-in as "base" and only list what differs.
/// </summary>
public static class ThemeService
{
    public const string DefaultTheme = "Night";

    private static ResourceDictionary? _dictionary;
    private static readonly List<ThemeFile> Themes = [];
    private static readonly HashSet<string> BuiltInNames = new(StringComparer.OrdinalIgnoreCase);

    public static ResolvedTheme Current { get; private set; } = null!;
    public static event Action? Changed;

    public static string CustomFolder => Path.Combine(AppSettings.AppDataDir, "themes");

    /// <summary>Problems found while loading custom themes, for the Settings window to show.</summary>
    public static List<string> LoadErrors { get; } = [];

    public static IReadOnlyList<ThemeFile> All => Themes;
    public static bool IsBuiltIn(string name) => BuiltInNames.Contains(name);

    /// <summary>(Re)reads built-in and custom themes. Cheap: a handful of small JSON files.</summary>
    public static void LoadCatalog()
    {
        Themes.Clear();
        BuiltInNames.Clear();
        LoadErrors.Clear();

        var asm = Assembly.GetExecutingAssembly();
        foreach (var res in asm.GetManifestResourceNames().Where(r => r.StartsWith("BadVault.Themes.Builtin.") && r.EndsWith(".json")).Order())
        {
            using var reader = new StreamReader(asm.GetManifestResourceStream(res)!);
            var theme = ThemeFile.Parse(reader.ReadToEnd());
            Themes.Add(theme);
            BuiltInNames.Add(theme.Name);
        }
        // Night first, then the rest alphabetically.
        Themes.Sort((a, b) => a.Name == DefaultTheme ? -1 : b.Name == DefaultTheme ? 1 : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        if (!Directory.Exists(CustomFolder)) return;
        foreach (var file in Directory.EnumerateFiles(CustomFolder, "*.json").Order())
        {
            try
            {
                var theme = ThemeFile.Parse(File.ReadAllText(file));
                if (BuiltInNames.Contains(theme.Name)) { LoadErrors.Add($"{Path.GetFileName(file)}: \"{theme.Name}\" is a built-in name, pick another"); continue; }
                ThemeResolver.Resolve([.. Themes, theme], theme.Name);   // validate now, not when it's picked
                Themes.Add(theme);
            }
            catch (Exception ex) { LoadErrors.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
        }
    }

    /// <summary>Applies a theme by name (falling back to Night if it's gone or broken).</summary>
    public static void Apply(string? name, string? accentOverride = null)
    {
        if (Themes.Count == 0) LoadCatalog();
        ResolvedTheme theme;
        try { theme = ThemeResolver.Resolve(Themes, name ?? DefaultTheme, accentOverride, BuiltInNames); }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            if (name != DefaultTheme) LoadErrors.Add($"Theme \"{name}\": {ex.Message}. Using {DefaultTheme}.");
            theme = ThemeResolver.Resolve(Themes, DefaultTheme, accentOverride, BuiltInNames);
        }

        var app = Application.Current;
        var dict = Build(theme);
        if (_dictionary is not null) app.Resources.MergedDictionaries.Remove(_dictionary);
        app.Resources.MergedDictionaries.Add(dict);   // last merged dictionary wins lookups
        _dictionary = dict;

        Current = theme;
        LanguageService.RegisterHighlighting(theme.Syntax);
        ViewModels.BrushCache.Clear();
        Changed?.Invoke();
    }

    /// <summary>Brush for a theme colour key, for code that can't use DynamicResource.</summary>
    public static Brush Brush(string key) => (Brush)Application.Current.Resources[BrushKey(key)];

    public static Color ToColor(Rgba c) => Color.FromArgb(c.A, c.R, c.G, c.B);

    /// <summary>
    /// UI key → resource names. Each colour is exposed as "{Key}Color" (Color) and a brush; most brushes
    /// share the key's name, a few keep older names the XAML already used.
    /// </summary>
    public static string BrushKey(string key) => key switch
    {
        "Border" => "BorderBrush",
        "Selection" => "SelectionBrush",
        "CurrentLine" => "CurrentLineBrush",
        _ => key,
    };

    /// <summary>The preview page's CSS variables for a theme, as the JSON object setTheme() expects.</summary>
    public static string PreviewVariablesJson(ResolvedTheme t)
    {
        Rgba Syn(string key, string fallback) => t.Syntax.TryGetValue(key, out var c) ? c : t[fallback];
        var vars = new Dictionary<string, string>
        {
            ["--bg"] = t["Bg2"].ToCss(), ["--bg2"] = t["Bg1"].ToCss(), ["--bg3"] = t["Bg3"].ToCss(), ["--border"] = t["Bg4"].ToCss(),
            ["--text"] = t["Text"].ToCss(), ["--dim"] = t["TextDim"].ToCss(), ["--faint"] = t["TextFaint"].ToCss(),
            ["--accent"] = t["Accent"].ToCss(), ["--accent2"] = t["Accent2"].ToCss(), ["--hashtag"] = Syn("Hashtag", "Accent2").ToCss(),
            ["--h1"] = Syn("Heading1", "Accent").ToCss(), ["--h2"] = Syn("Heading1", "Accent").ToCss(), ["--h3"] = Syn("Heading", "Accent").ToCss(),
            ["--strong"] = Syn("Bold", "Text").ToCss(), ["--code"] = Syn("Code", "Success").ToCss(), ["--link"] = Syn("Link", "Accent2").ToCss(),
            ["--success"] = t["Success"].ToCss(), ["--warning"] = t["Warning"].ToCss(), ["--danger"] = t["Danger"].ToCss(),
            ["--selection"] = t["Selection"].ToCss(), ["--scroll"] = t["ScrollThumbHover"].ToCss(),
            ["--stripe"] = (t.IsDark ? new Rgba(255, 255, 255, 4) : new Rgba(0, 0, 0, 6)).ToCss(),
        };
        return System.Text.Json.JsonSerializer.Serialize(vars);
    }

    private static ResourceDictionary Build(ResolvedTheme theme)
    {
        var d = new ResourceDictionary();
        foreach (var (key, value) in theme.Ui)
        {
            var color = ToColor(value);
            d[key + "Color"] = color;
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            d[BrushKey(key)] = brush;
        }

        var gradient = new LinearGradientBrush(ToColor(theme["Accent"]), ToColor(theme["Accent2"]), new Point(0, 0), new Point(1, 1));
        gradient.Freeze();
        d["AccentGradient"] = gradient;

        var art = new LinearGradientBrush(ToColor(theme["ArtA"]), ToColor(theme["ArtB"]), new Point(0, 0), new Point(1, 1));
        art.Freeze();
        d["ArtGradient"] = art;

        // Hashtags in the sidebar use the same colour as in the editor.
        var tag = new SolidColorBrush(ToColor(theme.Syntax.TryGetValue("Hashtag", out var h) ? h : theme["Accent2"]));
        tag.Freeze();
        d["HashtagBrush"] = tag;
        return d;
    }
}
