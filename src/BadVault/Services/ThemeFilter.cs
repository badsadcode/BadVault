namespace BadVault.Services;

/// <summary>One theme as the Theme Browser lists it.</summary>
public sealed record ThemeEntry(string Name, bool IsDark, bool IsBuiltIn, string? Description);

/// <summary>The Theme Browser's filter chips.</summary>
public enum ThemeKind { All, Dark, Light, BuiltIn, Custom, Favourites }

/// <summary>
/// Search, filter and order themes for the Theme Browser. WPF-free so it can be unit-tested.
/// Order: favourites first, then built-in themes (in their own order), then custom themes A–Z.
/// </summary>
public static class ThemeFilter
{
    public static List<ThemeEntry> Apply(IEnumerable<ThemeEntry> all, string? query, ThemeKind kind, IEnumerable<string> favourites)
    {
        var favs = new HashSet<string>(favourites, StringComparer.OrdinalIgnoreCase);
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return all
            .Select((t, index) => (t, index))
            .Where(x => kind switch
            {
                ThemeKind.Dark => x.t.IsDark,
                ThemeKind.Light => !x.t.IsDark,
                ThemeKind.BuiltIn => x.t.IsBuiltIn,
                ThemeKind.Custom => !x.t.IsBuiltIn,
                ThemeKind.Favourites => favs.Contains(x.t.Name),
                _ => true,
            })
            .Where(x => words.All(w => Matches(x.t, w)))
            .OrderBy(x => favs.Contains(x.t.Name) ? 0 : x.t.IsBuiltIn ? 1 : 2)
            .ThenBy(x => x.t.IsBuiltIn ? x.index.ToString("D6") : x.t.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.t)
            .ToList();
    }

    /// <summary>Every word must appear in the name or description, or be "dark"/"light".</summary>
    private static bool Matches(ThemeEntry t, string word) =>
        t.Name.Contains(word, StringComparison.OrdinalIgnoreCase)
        || (t.Description?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false)
        || (word.Equals("dark", StringComparison.OrdinalIgnoreCase) && t.IsDark)
        || (word.Equals("light", StringComparison.OrdinalIgnoreCase) && !t.IsDark);

    /// <summary>Add or remove a favourite. Returns whether it is now a favourite.</summary>
    public static bool ToggleFavourite(List<string> favourites, string name)
    {
        int i = favourites.FindIndex(f => f.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) { favourites.RemoveAt(i); return false; }
        favourites.Add(name);
        return true;
    }
}
