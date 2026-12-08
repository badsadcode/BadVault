using BadVault.Services;
using Xunit;

namespace BadVault.Tests;

public class ThemeFilterTests
{
    private static readonly ThemeEntry[] Catalog =
    [
        new("Night", true, true, "The default dark theme"),
        new("Daylight", false, true, "Bright and calm"),
        new("Ember", true, true, "Warm espresso darks"),
        new("Warsaw Winter", false, false, "Cold grey light with a red accent"),
        new("Accidental Plum", true, false, "Purple, by accident"),
        new("Goblin Archive", true, false, "Mossy greens for hoarders"),
    ];

    private static List<string> Names(IEnumerable<ThemeEntry> list) => list.Select(t => t.Name).ToList();

    [Fact]
    public void Built_ins_keep_their_order_and_custom_themes_follow_alphabetically()
    {
        var result = ThemeFilter.Apply(Catalog, "", ThemeKind.All, []);
        Assert.Equal(["Night", "Daylight", "Ember", "Accidental Plum", "Goblin Archive", "Warsaw Winter"], Names(result));
    }

    [Fact]
    public void Favourites_come_first()
    {
        var result = ThemeFilter.Apply(Catalog, null, ThemeKind.All, ["goblin archive", "Ember"]);
        Assert.Equal(["Ember", "Goblin Archive", "Night", "Daylight", "Accidental Plum", "Warsaw Winter"], Names(result));
    }

    [Theory]
    [InlineData(ThemeKind.Dark, "Night,Ember,Accidental Plum,Goblin Archive")]
    [InlineData(ThemeKind.Light, "Daylight,Warsaw Winter")]
    [InlineData(ThemeKind.BuiltIn, "Night,Daylight,Ember")]
    [InlineData(ThemeKind.Custom, "Accidental Plum,Goblin Archive,Warsaw Winter")]
    public void Filters(ThemeKind kind, string expected)
    {
        Assert.Equal(expected.Split(','), Names(ThemeFilter.Apply(Catalog, "", kind, [])));
    }

    [Fact]
    public void Favourites_filter_shows_only_favourites()
    {
        Assert.Equal(["Night"], Names(ThemeFilter.Apply(Catalog, "", ThemeKind.Favourites, ["Night"])));
    }

    [Theory]
    [InlineData("plum", "Accidental Plum")]
    [InlineData("WARM", "Ember")]                    // description, any case
    [InlineData("light red", "Warsaw Winter")]       // every word must match
    [InlineData("dark green", "Goblin Archive")]     // "dark"/"light" match the kind
    public void Search(string query, string expected)
    {
        Assert.Equal([expected], Names(ThemeFilter.Apply(Catalog, query, ThemeKind.All, [])));
    }

    [Fact]
    public void Toggling_a_favourite_adds_then_removes_it_ignoring_case()
    {
        var favs = new List<string>();
        Assert.True(ThemeFilter.ToggleFavourite(favs, "Night"));
        Assert.Equal(["Night"], favs);
        Assert.False(ThemeFilter.ToggleFavourite(favs, "night"));
        Assert.Empty(favs);
    }
}
