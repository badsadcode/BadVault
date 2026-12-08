using System.Text.RegularExpressions;
using BadVault.Services;
using Xunit;
using Xunit.Abstractions;

namespace BadVault.Tests;

public class ThemeTests(ITestOutputHelper output)
{
    private static readonly string Base = AppContext.BaseDirectory;

    private static List<ThemeFile> BuiltIns() =>
        Directory.GetFiles(Path.Combine(Base, "Themes"), "*.json").Select(f => ThemeFile.Parse(File.ReadAllText(f))).ToList();

    public static IEnumerable<object[]> ThemeNames() => BuiltIns().Select(t => new object[] { t.Name });

    /// <summary>Every colour name used by any .xshd file.</summary>
    private static HashSet<string> SyntaxNames() =>
        Directory.GetFiles(Path.Combine(Base, "Highlighting"), "*.xshd")
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "<Color\\s+name=\"([^\"]+)\"").Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void There_are_five_built_in_themes_with_unique_names()
    {
        var names = BuiltIns().Select(t => t.Name).ToList();
        Assert.Equal(5, names.Count);
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("Night", names);
    }

    [Theory, MemberData(nameof(ThemeNames))]
    public void Resolves_with_every_key_the_app_uses(string name)
    {
        var t = ThemeResolver.Resolve(BuiltIns(), name);
        foreach (var key in ThemeResolver.RequiredUi.Concat(["AccentHover", "AccentDim", "OnAccent", "Selection", "CurrentLine",
                     "SearchMatch", "BracketMatch", "Occurrence", "ScrollThumb", "ScrollThumbHover", "ScrollThumbActive",
                     "ArtA", "ArtB", "ArtIcon", "Folder", "Shadow"]))
            Assert.True(t.Ui.ContainsKey(key), $"{name} lacks {key}");
    }

    [Theory, MemberData(nameof(ThemeNames))]
    public void Covers_every_syntax_colour(string name)
    {
        var t = ThemeResolver.Resolve(BuiltIns(), name);
        var missing = SyntaxNames().Where(n => !t.Syntax.ContainsKey(n)).ToList();
        Assert.True(missing.Count == 0, $"{name} has no colour for: {string.Join(", ", missing)}");
    }

    /// <summary>WCAG: 4.5 for normal text (AA), 7 for High Contrast (AAA); 3 for large/secondary bits.</summary>
    [Theory, MemberData(nameof(ThemeNames))]
    public void Text_is_readable(string name)
    {
        var t = ThemeResolver.Resolve(BuiltIns(), name);
        bool hc = name == "High Contrast";
        var failures = new List<string>();
        void Need(string what, Rgba fg, Rgba bg, double min)
        {
            double c = ColorMath.Contrast(fg, bg);
            output.WriteLine($"{name,-14} {what,-28} {c,5:0.00} (need {min})");
            if (c < min) failures.Add($"{what}: {c:0.00} < {min}");
        }

        foreach (var bg in new[] { "Bg1", "Bg2" })
        {
            Need($"Text on {bg}", t["Text"], t[bg], hc ? 15 : 7);
            Need($"TextDim on {bg}", t["TextDim"], t[bg], hc ? 7 : 4.5);
            Need($"TextFaint on {bg}", t["TextFaint"], t[bg], hc ? 7 : 3.4);
            Need($"Accent on {bg}", t["Accent"], t[bg], hc ? 7 : 3);
        }
        Need("Text on Bg4 (selected row)", t["Text"], t["Bg4"], hc ? 7 : 4.5);
        Need("OnAccent on Accent", t["OnAccent"], t["Accent"], hc ? 7 : 4.5);
        Need("Text on Selection", t["Text"], ColorMath.Over(t["Selection"], t["Bg2"]), 4.5);
        foreach (var (key, color) in t.Syntax)
            Need($"syntax {key}", color, t["Bg2"], hc ? 7 : key is "Rule" or "Comment" or "Front" or "Quote" ? 3.4 : 4.5);

        Assert.True(failures.Count == 0, $"{name}:\n  " + string.Join("\n  ", failures));
    }

    [Fact]
    public void Accent_override_replaces_accent_and_derived_colours()
    {
        var plain = ThemeResolver.Resolve(BuiltIns(), "Night");
        var green = ThemeResolver.Resolve(BuiltIns(), "Night", "#22C55E");
        Assert.Equal(Rgba.Parse("#22C55E"), green["Accent"]);
        Assert.NotEqual(plain["Selection"], green["Selection"]);
        Assert.NotEqual(plain["AccentDim"], green["AccentDim"]);
        Assert.Equal(plain["Bg2"], green["Bg2"]);
        Assert.True(ColorMath.Contrast(green["OnAccent"], green["Accent"]) >= 4.5);
    }

    [Fact]
    public void Custom_theme_can_inherit_and_override()
    {
        var custom = ThemeFile.Parse("""
            { "name": "Noor's Purple", "base": "Night",
              // only what's different
              "ui": { "accent": "#C084FC" }, "syntax": { "Keyword": "#FF79C6" } }
            """);
        var t = ThemeResolver.Resolve([.. BuiltIns(), custom], "noor's purple");
        Assert.Equal(Rgba.Parse("#C084FC"), t["Accent"]);
        Assert.Equal(Rgba.Parse("#FF79C6"), t.Syntax["keyword"]);
        Assert.Equal(ThemeResolver.Resolve(BuiltIns(), "Night")["Bg2"], t["Bg2"]);
        Assert.True(t.IsDark);
    }

    [Fact]
    public void Bad_themes_fail_clearly()
    {
        Assert.ThrowsAny<Exception>(() => ThemeFile.Parse("{ \"ui\": {} }"));
        var incomplete = ThemeFile.Parse("""{ "name": "Half", "ui": { "Bg0": "#000000" } }""");
        var ex = Assert.Throws<InvalidOperationException>(() => ThemeResolver.Resolve([incomplete], "Half"));
        Assert.Contains("missing", ex.Message);
        var loopA = ThemeFile.Parse("""{ "name": "A", "base": "B" }""");
        var loopB = ThemeFile.Parse("""{ "name": "B", "base": "A" }""");
        Assert.Throws<InvalidOperationException>(() => ThemeResolver.Resolve([loopA, loopB], "A"));
        var badColour = ThemeFile.Parse("""{ "name": "Bad", "base": "Night", "ui": { "Accent": "purple" } }""");
        Assert.Throws<FormatException>(() => ThemeResolver.Resolve([.. BuiltIns(), badColour], "Bad"));
    }

    [Fact]
    public void Glyphs_are_darkened_only_on_light_themes()
    {
        var night = ThemeResolver.Resolve(BuiltIns(), "Night");
        var day = ThemeResolver.Resolve(BuiltIns(), "Daylight");
        Assert.Equal(Rgba.Parse("#FCD34D"), night.Glyph("#FCD34D"));
        Assert.True(ColorMath.Contrast(day.Glyph("#FCD34D"), day["Bg1"]) >= 3);
    }

    [Fact]
    public void Colour_parsing_and_formatting()
    {
        Assert.Equal(new Rgba(0xAA, 0xBB, 0xCC), Rgba.Parse("#ABC"));
        Assert.Equal(new Rgba(0x7C, 0x5C, 0xFA, 0x4D), Rgba.Parse("#4D7C5CFA"));
        Assert.Equal("#4D7C5CFA", Rgba.Parse("#4D7C5CFA").ToHex());
        Assert.Equal("rgba(124,92,250,0.302)", Rgba.Parse("#4D7C5CFA").ToCss());
        Assert.False(Rgba.TryParse("#12345", out _));
        Assert.Equal(21, ColorMath.Contrast(new Rgba(0, 0, 0), new Rgba(255, 255, 255)), 1);
    }
}
