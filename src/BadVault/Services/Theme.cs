using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BadVault.Services;

/// <summary>
/// A theme as written in a .json file. Only the base colours are required; everything else
/// (hover shades, selection, text on accent, scrollbars...) is derived unless the file sets it.
/// A theme can name a <see cref="Base"/> theme to inherit anything it leaves out.
/// </summary>
public sealed class ThemeFile
{
    public string Name { get; set; } = "";
    public string? Base { get; set; }
    public bool? IsDark { get; set; }
    public string? Description { get; set; }
    /// <summary>UI colours: Bg0..Bg4, Border, Text, TextDim, TextFaint, Accent, Accent2, Success, Warning, Danger, plus optional derived keys.</summary>
    public Dictionary<string, string> Ui { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Syntax colours by the names used in the .xshd files (Keyword, String, Heading1, Hashtag...).</summary>
    public Dictionary<string, string> Syntax { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static ThemeFile Parse(string json)
    {
        var t = JsonSerializer.Deserialize<ThemeFile>(json, Options) ?? throw new JsonException("Empty theme file");
        if (string.IsNullOrWhiteSpace(t.Name)) throw new JsonException("Theme has no \"name\"");
        // Dictionaries deserialized from JSON lose the comparer: put it back.
        t.Ui = new Dictionary<string, string>(t.Ui, StringComparer.OrdinalIgnoreCase);
        t.Syntax = new Dictionary<string, string>(t.Syntax, StringComparer.OrdinalIgnoreCase);
        return t;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);
}

/// <summary>A theme with inheritance and derived colours worked out: every key the app uses has a value.</summary>
public sealed class ResolvedTheme
{
    public required string Name { get; init; }
    public required bool IsDark { get; init; }
    public required bool IsBuiltIn { get; init; }
    public string? Description { get; init; }
    public required IReadOnlyDictionary<string, Rgba> Ui { get; init; }
    public required IReadOnlyDictionary<string, Rgba> Syntax { get; init; }

    public Rgba this[string key] => Ui[key];

    /// <summary>
    /// File-type glyph colours are pastel (made for dark backgrounds). On light themes they are
    /// darkened just enough to stay readable against the panel background.
    /// </summary>
    public Rgba Glyph(string hex)
    {
        var c = Rgba.Parse(hex);
        return IsDark ? c : ColorMath.EnsureContrast(c, Ui["Bg1"], 3.0);
    }
}

/// <summary>Loads, merges and derives themes. WPF-free so it can be unit-tested anywhere.</summary>
public static class ThemeResolver
{
    /// <summary>Colours every theme must provide (directly or through its base).</summary>
    public static readonly string[] RequiredUi =
        ["Bg0", "Bg1", "Bg2", "Bg3", "Bg4", "Border", "Text", "TextDim", "TextFaint", "Accent", "Accent2", "Success", "Warning", "Danger"];

    /// <summary>
    /// Resolves <paramref name="name"/> against <paramref name="all"/> (by name, case-insensitive),
    /// following Base links, then fills in derived colours. <paramref name="accentOverride"/> replaces
    /// the accent and everything derived from it.
    /// </summary>
    public static ResolvedTheme Resolve(IReadOnlyCollection<ThemeFile> all, string name, string? accentOverride = null, ISet<string>? builtInNames = null)
    {
        var byName = all.GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
        if (!byName.TryGetValue(name, out var theme)) throw new KeyNotFoundException($"No theme named \"{name}\"");

        // Walk the Base chain (root first), guarding against loops.
        var chain = new List<ThemeFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var t = theme; t is not null; t = t.Base is { } b && byName.TryGetValue(b, out var next) ? next : null)
        {
            if (!seen.Add(t.Name)) throw new InvalidOperationException($"Theme \"{name}\" has a Base loop");
            chain.Insert(0, t);
        }

        var ui = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var syntax = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool? isDark = null;
        foreach (var t in chain)
        {
            foreach (var (k, v) in t.Ui) ui[k] = v;
            foreach (var (k, v) in t.Syntax) syntax[k] = v;
            isDark = t.IsDark ?? isDark;
        }

        var missing = RequiredUi.Where(k => !ui.ContainsKey(k)).ToList();
        if (missing.Count > 0) throw new InvalidOperationException($"Theme \"{name}\" is missing: {string.Join(", ", missing)}");

        var c = ui.ToDictionary(kv => kv.Key, kv => Rgba.Parse(kv.Value), StringComparer.OrdinalIgnoreCase);
        bool dark = isDark ?? ColorMath.Luminance(c["Bg2"]) < 0.4;

        if (accentOverride is { Length: > 0 } && Rgba.TryParse(accentOverride, out var accent))
        {
            // Keep a picked accent readable: on light themes a pale accent is darkened just enough.
            c["Accent"] = ColorMath.EnsureContrast(accent with { A = 255 }, c["Bg2"], 3.0);
            // These were tuned to the theme's own accent: let them follow the new one.
            foreach (var k in new[] { "AccentHover", "AccentDim", "OnAccent", "Selection", "BracketMatch" }) c.Remove(k);
        }

        Derive(c, dark);

        return new ResolvedTheme
        {
            Name = theme.Name,
            IsDark = dark,
            IsBuiltIn = builtInNames?.Contains(theme.Name) ?? false,
            Description = theme.Description ?? chain.Select(t => t.Description).LastOrDefault(d => d is not null),
            Ui = c,
            Syntax = syntax.ToDictionary(kv => kv.Key, kv => Rgba.Parse(kv.Value), StringComparer.OrdinalIgnoreCase),
        };
    }

    private static void Derive(Dictionary<string, Rgba> c, bool dark)
    {
        void Default(string key, Func<Rgba> value) { if (!c.ContainsKey(key)) c[key] = value(); }
        var white = new Rgba(255, 255, 255);
        var black = new Rgba(0, 0, 0);

        Default("AccentHover", () => dark ? ColorMath.Mix(white, c["Accent"], 0.18) : ColorMath.Mix(black, c["Accent"], 0.12));
        Default("AccentDim", () => ColorMath.Mix(c["Accent"], c["Bg2"], dark ? 0.28 : 0.18));
        // Text on accent-coloured buttons: whichever of white / near-black reads better.
        Default("OnAccent", () => ColorMath.Contrast(white, c["Accent"]) >= ColorMath.Contrast(new Rgba(0x14, 0x12, 0x1F), c["Accent"])
            ? white : new Rgba(0x14, 0x12, 0x1F));
        Default("Selection", () => c["Accent"].WithAlpha(dark ? (byte)0x4D : (byte)0x40));
        Default("CurrentLine", () => (dark ? white : black).WithAlpha(dark ? (byte)0x0A : (byte)0x08));
        Default("SearchMatch", () => c["Warning"].WithAlpha(dark ? (byte)0x40 : (byte)0x55));
        Default("BracketMatch", () => c["Accent"].WithAlpha(0x30));
        Default("Occurrence", () => c["Accent2"].WithAlpha(dark ? (byte)0x38 : (byte)0x30));
        Default("ScrollThumb", () => (dark ? white : black).WithAlpha(0x33));
        Default("ScrollThumbHover", () => (dark ? white : black).WithAlpha(0x55));
        Default("ScrollThumbActive", () => (dark ? white : black).WithAlpha(0x77));
        Default("ArtA", () => c["AccentDim"]);
        Default("ArtB", () => ColorMath.Mix(c["Accent2"], c["Bg2"], dark ? 0.22 : 0.3));
        Default("ArtIcon", () => (dark ? white : black).WithAlpha(0x55));
        Default("Folder", () => dark ? Rgba.Parse("#C4A86B") : Rgba.Parse("#9A7330"));
        Default("Shadow", () => black.WithAlpha(dark ? (byte)0x8C : (byte)0x40));
    }
}

/// <summary>An sRGB colour with alpha.</summary>
public readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
{
    public static Rgba Parse(string s) => TryParse(s, out var c) ? c : throw new FormatException($"Not a colour: \"{s}\"");

    /// <summary>Accepts #RGB, #RRGGBB and #AARRGGBB (WPF order).</summary>
    public static bool TryParse(string? s, out Rgba c)
    {
        c = default;
        if (s is null) return false;
        s = s.Trim();
        if (!s.StartsWith('#')) return false;
        var h = s[1..];
        if (h.Length == 3) h = string.Concat(h.Select(ch => new string(ch, 2)));
        if (h.Length is not (6 or 8) || !uint.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v)) return false;
        c = h.Length == 6
            ? new Rgba((byte)(v >> 16), (byte)(v >> 8), (byte)v)
            : new Rgba((byte)(v >> 16), (byte)(v >> 8), (byte)v, (byte)(v >> 24));
        return true;
    }

    public Rgba WithAlpha(byte a) => this with { A = a };

    /// <summary>#RRGGBB, or #AARRGGBB when not opaque (WPF order).</summary>
    public string ToHex() => A == 255 ? $"#{R:X2}{G:X2}{B:X2}" : $"#{A:X2}{R:X2}{G:X2}{B:X2}";

    /// <summary>CSS form: #RRGGBB or rgba(r,g,b,a).</summary>
    public string ToCss() => A == 255 ? $"#{R:X2}{G:X2}{B:X2}" : $"rgba({R},{G},{B},{(A / 255.0).ToString("0.###", CultureInfo.InvariantCulture)})";

    public override string ToString() => ToHex();
}

public static class ColorMath
{
    /// <summary>t of <paramref name="a"/> plus (1−t) of <paramref name="b"/>. Alpha comes from <paramref name="b"/>.</summary>
    public static Rgba Mix(Rgba a, Rgba b, double t) => new(
        (byte)Math.Round(a.R * t + b.R * (1 - t)),
        (byte)Math.Round(a.G * t + b.G * (1 - t)),
        (byte)Math.Round(a.B * t + b.B * (1 - t)),
        b.A);

    /// <summary>WCAG relative luminance.</summary>
    public static double Luminance(Rgba c)
    {
        static double Ch(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
    }

    /// <summary>WCAG contrast ratio (1–21). Translucent foregrounds are composited over the background first.</summary>
    public static double Contrast(Rgba fg, Rgba bg)
    {
        if (fg.A < 255) fg = Over(fg, bg);
        double a = Luminance(fg), b = Luminance(bg);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    public static Rgba Over(Rgba fg, Rgba bg) => Mix(fg with { A = 255 }, bg with { A = 255 }, fg.A / 255.0);

    /// <summary>Moves <paramref name="c"/> towards black or white (away from the background) until it reaches <paramref name="min"/> contrast.</summary>
    public static Rgba EnsureContrast(Rgba c, Rgba bg, double min)
    {
        var target = Luminance(bg) > 0.4 ? new Rgba(0, 0, 0) : new Rgba(255, 255, 255);
        for (double t = 0; t <= 1.0001; t += 0.05)
        {
            var candidate = Mix(target, c, t) with { A = c.A };
            if (Contrast(candidate, bg) >= min) return candidate;
        }
        return target;
    }
}
