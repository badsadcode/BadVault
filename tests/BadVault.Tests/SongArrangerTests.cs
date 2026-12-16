using BadVault.Services;
using Xunit;

namespace BadVault.Tests;

/// <summary>Sorting and month / folder headings for the song list.</summary>
public class SongArrangerTests
{
    private sealed record Row(string Path, string Title, string Artist, double DurationSeconds, DateTime Date,
        int Rating = 0, int Plays = 0, DateTime? LastPlayed = null, string Album = "", string Genre = "") : ISongRow;

    private static readonly string Root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Suno");
    private static readonly HashSet<string> Nothing = new();

    private static Row Song(string file, string title, string artist = "", double seconds = 100, string date = "2026-05-15")
        => new(System.IO.Path.Combine(Root, file.Replace('/', System.IO.Path.DirectorySeparatorChar)), title, artist, seconds,
               DateTime.SpecifyKind(DateTime.Parse(date + " 12:00", System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc));

    // In library order.
    private static readonly Row[] Songs =
    [
        Song("a.mp3", "Track 10", "Zed", 200, "2026-04-02"),
        Song("b.mp3", "track 2", "", 100, "2026-05-20"),
        Song("remix/c.mp3", "Älv", "abba", 300, "2025-12-31"),
        Song("remix/d.mp3", "Zoo", "Zed", 100, "2026-04-20"),
    ];

    private static string Order(SongSort sort, bool reverse = false, SongGrouping grouping = SongGrouping.None)
        => string.Concat(SongArranger.Sort(Songs, sort, reverse, grouping).Select(s => System.IO.Path.GetFileNameWithoutExtension(s.Path)));

    [Theory]
    [InlineData(SongSort.File, false, "abcd")]
    [InlineData(SongSort.File, true, "dcba")]
    [InlineData(SongSort.Date, false, "bdac")]
    [InlineData(SongSort.Date, true, "cadb")]
    [InlineData(SongSort.Length, false, "cabd")]  // longest first, ties in library order
    [InlineData(SongSort.Length, true, "bdac")]
    [InlineData(SongSort.Artist, false, "cadb")]  // no artist: last
    [InlineData(SongSort.Artist, true, "adcb")]   // … both ways
    public void Sorts(SongSort sort, bool reverse, string expected) => Assert.Equal(expected, Order(sort, reverse));

    [Theory]
    [InlineData(SongSort.Rating, false, "cabd")]
    [InlineData(SongSort.Rating, true, "acbd")]      // unrated last either way
    [InlineData(SongSort.Plays, false, "adbc")]
    [InlineData(SongSort.Plays, true, "bcda")]       // never played first
    [InlineData(SongSort.LastPlayed, false, "dabc")]
    [InlineData(SongSort.LastPlayed, true, "adbc")]  // never played last
    public void Sorts_by_what_you_did_with_them(SongSort sort, bool reverse, string expected)
    {
        DateTime day = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Row[] rows = [Songs[0] with { Rating = 2, Plays = 9, LastPlayed = day }, Songs[1], Songs[2] with { Rating = 5 }, Songs[3] with { Plays = 1, LastPlayed = day.AddDays(3) }];
        Assert.Equal(expected, string.Concat(SongArranger.Sort(rows, sort, reverse, SongGrouping.None).Select(s => System.IO.Path.GetFileNameWithoutExtension(s.Path))));
    }

    [Fact]
    public void Titles_sort_like_people_expect() // numbers by value, case ignored
    {
        string order = Order(SongSort.Title);
        Assert.True(order.IndexOf('b') < order.IndexOf('a'), "track 2 before Track 10");
    }

    [Fact]
    public void Months_run_newest_first_and_keep_the_chosen_order_inside()
    {
        Assert.Equal("bdac", Order(SongSort.Date, grouping: SongGrouping.Month));
        Assert.Equal("badc", Order(SongSort.Length, grouping: SongGrouping.Month));
        Assert.Equal("cadb", Order(SongSort.Date, reverse: true, SongGrouping.Month)); // oldest first means the months too
        var rows = SongArranger.Rows(SongArranger.Sort(Songs, SongSort.Date, false, SongGrouping.Month), SongGrouping.Month, Nothing, [Root]);
        Assert.Equal(["May 2026 1", "April 2026 2", "December 2025 1"], rows.OfType<SongGroup>().Select(g => $"{g.Label} {g.Count}"));
        Assert.Equal(7, rows.Count);
        Assert.IsType<SongGroup>(rows[0]);
        Assert.Same(Songs[1], rows[1]);
    }

    [Fact]
    public void Folders_are_named_from_the_music_folder_on()
    {
        var ordered = SongArranger.Sort(Songs, SongSort.Title, false, SongGrouping.Folder);
        var labels = SongArranger.Rows(ordered, SongGrouping.Folder, Nothing, [Root + System.IO.Path.DirectorySeparatorChar]).OfType<SongGroup>().Select(g => $"{g.Label} in {g.Where}");
        Assert.Equal(["Suno in ", "remix in Suno"], labels);
        // A dropped file from somewhere else goes by its own folder's name.
        Assert.Equal("remix", SongArranger.Rows([Songs[2]], SongGrouping.Folder, Nothing, []).OfType<SongGroup>().Single().Label);
    }

    [Fact]
    public void Folded_groups_hide_their_songs_but_stay_in_the_play_order()
    {
        var ordered = SongArranger.Sort(Songs, SongSort.File, false, SongGrouping.Folder);
        var keys = SongArranger.Keys(Songs, SongGrouping.Folder);
        Assert.Equal(2, keys.Count);
        var rows = SongArranger.Rows(ordered, SongGrouping.Folder, keys, [Root]);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.True(((SongGroup)r).IsCollapsed));
        Assert.Equal(4, ordered.Count);
    }

    [Fact]
    public void A_song_is_dated_by_its_tag_or_else_by_the_older_file_date()
    {
        DateTime jan = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), mar = jan.AddMonths(2), dec = jan.AddMonths(-1);
        var song = new Song("x.mp3", 1, Modified: jan, Added: mar, new SongTags());
        Assert.Equal(jan, song.Date); // copied to this disk in March, but it existed in January
        Assert.Equal(dec, (song with { Tags = new SongTags { Created = dec } }).Date);
        Assert.Equal(new DateTime(2026, 4, 30, 22, 15, 1, DateTimeKind.Utc), SongTags.CreatedIn("made with suno; created=2026-05-01T00:15:01.123456+02:00; id=abc")!.Value, TimeSpan.FromSeconds(1));
        Assert.Equal(new DateTime(2026, 5, 1, 0, 15, 1, DateTimeKind.Utc), SongTags.CreatedIn("made with suno; created=2026-05-01T00:15:01.123Z; id=abc")!.Value, TimeSpan.FromSeconds(1));
        Assert.Null(SongTags.CreatedIn("created=someday"));
        Assert.Null(SongTags.CreatedIn(null));
    }
}
