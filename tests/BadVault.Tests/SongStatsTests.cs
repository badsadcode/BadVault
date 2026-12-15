using BadVault.Services;
using Xunit;

namespace BadVault.Tests;

/// <summary>Ratings and play counts: kept, carried along, and never lost.</summary>
public sealed class SongStatsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bv-stats").FullName;
    private static readonly DateTime Noon = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose() => Directory.Delete(_dir, true);

    private string Store => Path.Combine(_dir, "data", "music-stats.json");

    private string Song(string name, string content = "x")
    {
        string p = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }

    [Fact]
    public void Ratings_and_plays_are_remembered()
    {
        string a = Song("a.mp3"), b = Song("b.mp3");
        var stats = new SongStats(Store);
        stats.Rate([a, b], 4);
        stats.Rate([b], 9); // no such thing
        stats.CountPlay(a, Noon);
        stats.CountPlay(a, Noon.AddDays(1));

        var later = new SongStats(Store);
        Assert.Equal((4, 2, Noon.AddDays(1)), (later.Of(a).Rating, later.Of(a).Plays, later.Of(a).LastPlayed!.Value));
        Assert.Equal(DateTimeKind.Utc, later.Of(a).LastPlayed!.Value.Kind);
        Assert.Equal(5, later.Of(b).Rating);
        Assert.Equal(0, later.Of("nobody.mp3").Rating);
        later.Rate([a], 0);
        Assert.Equal((0, 2), (new SongStats(Store).Of(a).Rating, new SongStats(Store).Of(a).Plays));
    }

    [Fact]
    public void A_moved_song_takes_its_stats_along()
    {
        string a = Song("a.mp3", "this very song");
        var stats = new SongStats(Store);
        stats.Rate([a], 5);
        string moved = Path.Combine(_dir, "new", "a.mp3");
        Assert.Equal(0, stats.Adopt([(moved, 14)])); // the original is still there: this is a copy
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        File.Move(a, moved);
        Assert.Equal(0, stats.Adopt([(Path.Combine(_dir, "other", "a.mp3"), 99)])); // same name, another song
        Assert.Equal(1, stats.Adopt([(moved, 14)]));
        Assert.Equal(5, new SongStats(Store).Of(moved).Rating);
        Assert.Equal(5, stats.Of(a).Rating); // kept, in case the drive was only unplugged
    }

    [Fact]
    public void Two_possible_originals_are_not_guessed_between()
    {
        string a = Song("1/a.mp3"), b = Song("2/a.mp3");
        var stats = new SongStats(Store);
        stats.Rate([a], 1);
        stats.Rate([b], 5);
        File.Delete(a);
        File.Delete(b);
        Assert.Equal(0, stats.Adopt([(Path.Combine(_dir, "3", "a.mp3"), 1)]));
    }

    [Fact]
    public void A_damaged_file_is_put_aside_not_overwritten()
    {
        Song("data/music-stats.json", "{ \"precious\": ");
        var stats = new SongStats(Store);
        Assert.NotNull(stats.Problem);
        stats.Rate([Song("a.mp3")], 3);
        string aside = Directory.GetFiles(Path.GetDirectoryName(Store)!, "*.damaged-*").Single();
        Assert.Contains("precious", File.ReadAllText(aside));
        Assert.Null(new SongStats(Store).Problem);
    }

    [Fact]
    public void A_song_counts_once_after_half_of_it_or_four_minutes()
    {
        var c = new PlayCounter();
        c.Start();
        Assert.False(c.Heard(50, 180));
        Assert.True(c.Heard(40, 180));
        Assert.False(c.Heard(90, 180)); // once
        c.Start(); // again
        Assert.False(c.Heard(89, 180));
        Assert.True(c.Heard(1, 180));
        c.Start();
        Assert.False(c.Heard(239, 3600));
        Assert.True(c.Heard(1, 3600));
        c.Start();
        Assert.False(c.Heard(100, 0)); // length not known yet
    }
}
