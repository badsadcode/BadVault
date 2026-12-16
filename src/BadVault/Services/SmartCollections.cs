using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BadVault.Services;

public enum RuleField { Rating, Plays, LastPlayed, Date, Length, Title, Artist, Album, Genre, Folder }

public enum RuleOp
{
    AtLeast, AtMost, Exactly,       // numbers
    InLast, NotInLast,              // dates, in days
    Contains, NotContains, Equals,  // text
}

/// <summary>One condition: "rating is at least 4". <see cref="Number"/> or <see cref="Text"/> is used, as the field needs.</summary>
public sealed record SmartRule(RuleField Field, RuleOp Op, double Number = 0, string Text = "")
{
    public static readonly RuleOp[] NumberOps = [RuleOp.AtLeast, RuleOp.AtMost, RuleOp.Exactly];
    public static readonly RuleOp[] DateOps = [RuleOp.InLast, RuleOp.NotInLast];
    public static readonly RuleOp[] TextOps = [RuleOp.Contains, RuleOp.NotContains, RuleOp.Equals];

    public static RuleOp[] OpsFor(RuleField field) => field switch
    {
        RuleField.Rating or RuleField.Plays or RuleField.Length => NumberOps,
        RuleField.LastPlayed or RuleField.Date => DateOps,
        _ => TextOps,
    };

    public bool Matches(ISongRow s, DateTime nowUtc) => Field switch
    {
        RuleField.Rating => Compare(s.Rating),
        RuleField.Plays => Compare(s.Plays),
        RuleField.Length => Op == RuleOp.Exactly ? Math.Round(s.DurationSeconds / 60) == Number : Compare(s.DurationSeconds / 60), // minutes
        RuleField.LastPlayed => Recent(s.LastPlayed, nowUtc),
        RuleField.Date => Recent(s.Date, nowUtc),
        RuleField.Title => Compare(s.Title),
        RuleField.Artist => Compare(s.Artist),
        RuleField.Album => Compare(s.Album),
        RuleField.Genre => Compare(s.Genre),
        RuleField.Folder => Compare(Path.GetDirectoryName(s.Path) ?? ""),
        _ => true,
    };

    private bool Compare(double value) => Op switch
    {
        RuleOp.AtLeast => value >= Number,
        RuleOp.AtMost => value <= Number,
        RuleOp.Exactly => value == Number,
        _ => true,
    };

    /// <summary>Never played counts as "not in the last … days".</summary>
    private bool Recent(DateTime? when, DateTime now)
    {
        bool recent = when is { } w && w >= now.AddDays(-Number);
        return Op == RuleOp.InLast ? recent : Op != RuleOp.NotInLast || !recent;
    }

    private bool Compare(string value)
    {
        string text = Text.Trim();
        if (text.Length == 0) return true; // nothing typed yet
        return Op switch
        {
            RuleOp.Contains => value.Contains(text, StringComparison.OrdinalIgnoreCase),
            RuleOp.NotContains => !value.Contains(text, StringComparison.OrdinalIgnoreCase),
            RuleOp.Equals => value.Trim().Equals(text, StringComparison.OrdinalIgnoreCase),
            _ => true,
        };
    }
}

/// <summary>
/// A playlist that fills itself: the songs that match all (or any) of its rules, in its own order, optionally only the
/// first so many of them ("the 100 most played").
/// </summary>
public sealed record SmartCollection(string Name, IReadOnlyList<SmartRule> Rules)
{
    public bool MatchAny { get; init; }
    public SongSort Sort { get; init; }
    public bool Reversed { get; init; }
    /// <summary>0: all of them.</summary>
    public int Limit { get; init; }

    /// <summary>The matching songs. <paramref name="songs"/> must be in library order.</summary>
    public List<T> Pick<T>(IEnumerable<T> songs, DateTime nowUtc) where T : ISongRow
    {
        var match = Rules.Count == 0 ? songs
            : MatchAny ? songs.Where(s => Rules.Any(r => r.Matches(s, nowUtc)))
            : songs.Where(s => Rules.All(r => r.Matches(s, nowUtc)));
        var sorted = SongArranger.Sort(match, Sort, Reversed, SongGrouping.None);
        return Limit > 0 && sorted.Count > Limit ? sorted.GetRange(0, Limit) : sorted;
    }

    /// <summary>What a new user starts with; all can be changed or deleted.</summary>
    public static List<SmartCollection> Starters() =>
    [
        new("Favourites", [new(RuleField.Rating, RuleOp.AtLeast, 4)]) { Sort = SongSort.Rating },
        new("Most played", [new(RuleField.Plays, RuleOp.AtLeast, 1)]) { Sort = SongSort.Plays, Limit = 100 },
        new("Never played", [new(RuleField.Plays, RuleOp.AtMost, 0)]),
        new("New this month", [new(RuleField.Date, RuleOp.InLast, 30)]) { Sort = SongSort.Date },
        new("Not heard lately", [new(RuleField.Plays, RuleOp.AtLeast, 1), new(RuleField.LastPlayed, RuleOp.NotInLast, 30)]) { Sort = SongSort.LastPlayed, Reversed = true },
    ];
}

/// <summary>The smart collections, in smart-collections.json in the data folder.</summary>
public sealed class SmartCollectionStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly PreciousFile<List<SmartCollection>> _file;
    private readonly List<SmartCollection> _all;

    public IReadOnlyList<SmartCollection> All => _all;
    public string? Problem => _file.Problem;

    public SmartCollectionStore(string path)
    {
        _file = new(path, Json);
        _all = _file.Load("smart collections")?.Where(c => c is { Name: not null, Rules: not null }).ToList() ?? SmartCollection.Starters();
    }

    /// <summary>Add a collection, or replace <paramref name="old"/> with it.</summary>
    public SmartCollection Put(SmartCollection collection, SmartCollection? old = null)
    {
        string name = collection.Name.Trim().Length > 0 ? collection.Name.Trim() : "Smart collection", free = name;
        for (int n = 2; _all.Exists(c => !ReferenceEquals(c, old) && c.Name.Equals(free, StringComparison.OrdinalIgnoreCase)); n++) free = $"{name} {n}";
        collection = collection with { Name = free };
        int at = old is null ? -1 : _all.FindIndex(c => ReferenceEquals(c, old));
        if (at >= 0) _all[at] = collection; else _all.Add(collection);
        _file.Save(_all);
        return collection;
    }

    public void Delete(SmartCollection collection)
    {
        _all.RemoveAll(c => ReferenceEquals(c, collection));
        _file.Save(_all);
    }
}
