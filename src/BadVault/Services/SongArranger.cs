using System.Globalization;
using System.IO;

namespace BadVault.Services;

/// <summary>File is the library's own order: folder by folder, by file name.</summary>
public enum SongSort { File, Date, Title, Artist, Length, Rating, Plays, LastPlayed }
public enum SongGrouping { None, Month, Folder }

/// <summary>What the arranger needs to know about a song.</summary>
public interface ISongRow
{
    string Path { get; }
    string Title { get; }
    string Artist { get; }
    string Album { get; }
    string Genre { get; }
    double DurationSeconds { get; }
    /// <summary>UTC.</summary>
    DateTime Date { get; }
    /// <summary>1 to 5 stars, 0 if not rated.</summary>
    int Rating { get; }
    int Plays { get; }
    DateTime? LastPlayed { get; }
}

/// <summary>A heading in the song list. <see cref="Key"/> identifies it between rebuilds (what is folded up).</summary>
/// <param name="Where">For a folder inside a music folder: what it is in ("" otherwise).</param>
public sealed record SongGroup(string Key, string Label, string Where, int Count, bool IsCollapsed)
{
    /// <summary>List rows are songs or headings; the list styles them apart by this.</summary>
    public bool IsHeader => true;
}

/// <summary>
/// Puts the songs in the order the user picked, optionally under month or folder headings. WPF-free and unit-tested.
/// The list gets one flat run of rows (headings and songs): WPF's own grouping is slow with thousands of songs.
/// </summary>
public static class SongArranger
{
    /// <summary>
    /// The songs in order: this is also the order they play in. <paramref name="songs"/> come in their own order (the
    /// library's, a playlist's), which is what <see cref="SongSort.File"/> keeps and what settles ties. Dates start with the newest, and length, rating and plays with the most; <paramref name="reverse"/> flips that.
    /// Month headings always run newest first unless the dates themselves are reversed; folders are alphabetical.
    /// </summary>
    public static List<T> Sort<T>(IEnumerable<T> songs, SongSort sort, bool reverse, SongGrouping grouping) where T : ISongRow
    {
        var list = songs.ToList();
        if (sort == SongSort.File && reverse) list.Reverse();
        IEnumerable<T> ordered = sort switch
        {
            SongSort.Date => By(list, s => s.Date, Comparer<DateTime>.Default, !reverse),
            SongSort.Length => By(list, s => s.DurationSeconds, Comparer<double>.Default, !reverse),
            SongSort.Title => By(list, s => s.Title, Names, reverse),
            // Songs without an artist go last either way.
            SongSort.Artist => By(list, s => s.Artist, Names, reverse).OrderBy(s => s.Artist.Length == 0),
            // Songs that were never rated or played have no place in those orders: last either way.
            SongSort.Rating => By(list, s => s.Rating, Comparer<int>.Default, !reverse).OrderBy(s => s.Rating == 0),
            SongSort.LastPlayed => By(list, s => s.LastPlayed ?? default, Comparer<DateTime>.Default, !reverse).OrderBy(s => s.LastPlayed is null),
            // … but "least played first" is how you find what you've never heard.
            SongSort.Plays => By(list, s => s.Plays, Comparer<int>.Default, !reverse),
            _ => list,
        };
        // These sorts are stable, so the order within a heading is the one picked above.
        return grouping switch
        {
            SongGrouping.Month => By(ordered, s => MonthKey(s.Date), StringComparer.Ordinal, !(sort == SongSort.Date && reverse)).ToList(),
            SongGrouping.Folder => ordered.OrderBy(s => FolderOf(s.Path), Names).ToList(),
            _ => ordered.ToList(),
        };
    }

    /// <summary>
    /// The rows to show: <paramref name="ordered"/> (from <see cref="Sort"/>) with headings put in, and folded groups left out.
    /// </summary>
    /// <param name="musicFolders">Folders say where they are from these on: "Suno\Remixes", not the whole path.</param>
    public static List<object> Rows<T>(IReadOnlyList<T> ordered, SongGrouping grouping, IReadOnlySet<string> collapsed, IReadOnlyList<string> musicFolders)
        where T : class, ISongRow
    {
        var rows = new List<object>(ordered.Count + 64);
        if (grouping == SongGrouping.None) { rows.AddRange(ordered); return rows; }
        string KeyOf(T s) => grouping == SongGrouping.Month ? MonthKey(s.Date) : FolderOf(s.Path);
        for (int i = 0; i < ordered.Count;)
        {
            string key = KeyOf(ordered[i]);
            int end = i + 1;
            while (end < ordered.Count && KeyOf(ordered[end]).Equals(key, StringComparison.OrdinalIgnoreCase)) end++;
            bool folded = collapsed.Contains(key);
            var (label, where) = grouping == SongGrouping.Month
                ? (ordered[i].Date.ToLocalTime().ToString("MMMM yyyy", CultureInfo.InvariantCulture), "")
                : FolderLabel(key, musicFolders);
            rows.Add(new SongGroup(key, label, where, end - i, folded));
            if (!folded) for (int k = i; k < end; k++) rows.Add(ordered[k]);
            i = end;
        }
        return rows;
    }

    /// <summary>Every heading's key (to fold them all up).</summary>
    public static HashSet<string> Keys<T>(IEnumerable<T> songs, SongGrouping grouping) where T : ISongRow => grouping switch
    {
        SongGrouping.Month => songs.Select(s => MonthKey(s.Date)).ToHashSet(StringComparer.OrdinalIgnoreCase),
        SongGrouping.Folder => songs.Select(s => FolderOf(s.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase),
        _ => new(StringComparer.OrdinalIgnoreCase),
    };

    /// <summary>Like Explorer: "2 Fast" before "10 Years", and upper or lower case doesn't matter.</summary>
    private static readonly StringComparer Names = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    private static IOrderedEnumerable<T> By<T, TKey>(IEnumerable<T> songs, Func<T, TKey> key, IComparer<TKey> comparer, bool descending)
        => descending ? songs.OrderByDescending(key, comparer) : songs.OrderBy(key, comparer);

    private static string MonthKey(DateTime date) => date.ToLocalTime().ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private static string FolderOf(string path) => Path.GetDirectoryName(path) ?? "";

    private static (string Name, string Where) FolderLabel(string folder, IReadOnlyList<string> musicFolders)
    {
        foreach (var f in musicFolders)
        {
            string root = f.TrimEnd('\\', '/'), name = Path.GetFileName(root);
            if (name.Length == 0) name = root; // a whole drive
            if (folder.TrimEnd('\\', '/').Equals(root, StringComparison.OrdinalIgnoreCase)) return (name, "");
            if (folder.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return (Path.GetFileName(folder), Path.GetDirectoryName(name + folder[root.Length..]) ?? "");
        }
        return (Path.GetFileName(folder) is { Length: > 0 } n ? n : folder, "");
    }
}
