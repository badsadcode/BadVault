using System.Text;
using BadVault.Services;
using Xunit;

namespace BadVault.Tests;

/// <summary>Playlist files, and collections that fill themselves.</summary>
public sealed class PlaylistTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bv-lists").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private string P(params string[] parts) => Path.Combine([_dir, .. parts]);
    private PlaylistEntry E(string name, double seconds = 100) => new(P("music", name), "T " + name, seconds);
    private static string[] Names(IEnumerable<PlaylistEntry> e) => e.Select(x => Path.GetFileName(x.Path)).ToArray();

    // ------------------------------------------------------------------ m3u

    [Fact]
    public void Written_playlists_read_back_the_same_relative_or_not()
    {
        PlaylistEntry[] songs = [E("a, b.mp3", 61.4), E("#1 hit.mp3"), new(P("music", "sub", "zażółć.mp3"), "Žluťoučký – kůň", 0)];
        foreach (var relativeTo in new[] { null, P("music"), P("elsewhere") })
        {
            string text = M3u.Write("Road\ntrip", songs, relativeTo);
            var (name, back) = M3u.Parse(text, relativeTo ?? _dir);
            Assert.Equal("Road trip", name);
            Assert.Equal(songs.Select(s => s.Path), back.Select(s => s.Path));
            Assert.Equal(songs.Select(s => s.Title), back.Select(s => s.Title));
            Assert.Equal([61, 100, 0], back.Select(s => s.Seconds));
        }
        Assert.DoesNotContain(_dir, M3u.Write("x", songs, P("music"))); // movable together with the music
    }

    [Fact]
    public void Playlists_from_other_players_are_understood()
    {
        string text = "﻿#EXTM3U\r\n#EXTVLCOPT:x\r\n#EXTINF:12 tvg-id=\"q\",Some, title\r\nsub\\one.mp3\r\n\r\n../two.mp3\r\nhttp://radio.example/stream\r\n"
                      + new Uri(P("three x.mp3")).AbsoluteUri;
        var (name, e) = M3u.Parse(text, P("lists"));
        Assert.Null(name);
        Assert.Equal([P("lists", "sub", "one.mp3"), P("two.mp3"), P("three x.mp3")], e.Select(x => x.Path));
        Assert.Equal(("Some, title", 12.0), (e[0].Title, e[0].Seconds));
        Assert.Equal("", e[1].Title);
    }

    [Fact]
    public void Old_playlists_that_arent_utf8_still_load()
    {
        File.WriteAllBytes(P("old.m3u"), Encoding.Latin1.GetBytes("café.mp3\n"));
        Assert.Single(M3u.Load(P("old.m3u")).Entries);
    }

    // ------------------------------------------------------------------ the store

    [Fact]
    public void Playlists_are_kept_between_starts()
    {
        var store = new PlaylistStore(P("playlists"));
        var p = store.Create("Mix: 80's/90's?", [E("a.mp3"), E("b.mp3"), E("a.mp3")]);
        Assert.Equal("mix: 80's/90's? 2", store.Create("mix: 80's/90's?", []).Name);
        Assert.Equal(1, store.Add(p, [E("b.mp3"), E("c.mp3")]));
        store.MoveBefore(p, E("c.mp3").Path, E("a.mp3").Path);
        store.MoveBefore(p, E("a.mp3").Path, null);
        Assert.Equal(["c.mp3", "b.mp3", "a.mp3"], Names(p.Entries));
        store.Remove(p, [E("b.mp3").Path]);
        store.Rename(p, "Synth");

        var later = new PlaylistStore(P("playlists"));
        Assert.Equal(["mix: 80's/90's? 2", "Synth"], later.All.Select(x => x.Name));
        Assert.Equal(["c.mp3", "a.mp3"], Names(later.All[1].Entries));
        later.Delete(later.All[1]);
        Assert.Single(new PlaylistStore(P("playlists")).All);
        Assert.Single(Directory.GetFiles(P("playlists", "deleted"))); // not gone for good
    }

    [Fact]
    public void Entries_follow_songs_that_moved_but_only_when_its_clear_which()
    {
        var store = new PlaylistStore(P("playlists"));
        var p = store.Create("x", [E("a.mp3"), E("b.mp3"), E("c.mp3"), E("here.mp3")]);
        Directory.CreateDirectory(P("music"));
        File.WriteAllText(P("music", "here.mp3"), "x");
        Song S(string folder, string name, double seconds) => new(P(folder, name), 1, default, default, new SongTags { Seconds = seconds });
        int mended = store.Follow([S("new", "a.mp3", 100.3), S("new", "b.mp3", 250), S("1", "c.mp3", 100), S("2", "c.mp3", 100), S("new", "here.mp3", 100)]);
        Assert.Equal(1, mended);
        Assert.Equal([P("new", "a.mp3"), P("music", "b.mp3"), P("music", "c.mp3"), P("music", "here.mp3")], new PlaylistStore(P("playlists")).All[0].Entries.Select(e => e.Path));
    }

    // ------------------------------------------------------------------ smart collections

    private sealed record Row(string Title, int Rating = 0, int Plays = 0, int? PlayedDaysAgo = null, int DaysOld = 400, double DurationSeconds = 180,
        string Artist = "", string Album = "", string Genre = "") : ISongRow
    {
        public string Path => System.IO.Path.Combine("music", "Remixes", Title + ".mp3");
        public DateTime Date => Now.AddDays(-DaysOld);
        public DateTime? LastPlayed => PlayedDaysAgo is { } d ? Now.AddDays(-d) : null;
    }

    private static readonly DateTime Now = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Row[] Songs =
    [
        new("a", Rating: 5, Plays: 9, PlayedDaysAgo: 2, Artist: "Saltpine", Genre: "Synthwave"),
        new("b", Rating: 4, Plays: 3, PlayedDaysAgo: 60, DurationSeconds: 620),
        new("c", DaysOld: 3, Artist: "saltpine trio"),
        new("d", Rating: 2, Plays: 20, PlayedDaysAgo: 90),
    ];

    private static string Pick(SmartCollection c) => string.Concat(c.Pick(Songs, Now).Select(s => s.Title));
    private static string Pick(RuleField f, RuleOp op, double n = 0, string text = "") => Pick(new SmartCollection("x", [new(f, op, n, text)]));

    [Fact]
    public void Rules_match_what_they_say()
    {
        Assert.Equal("ab", Pick(RuleField.Rating, RuleOp.AtLeast, 4));
        Assert.Equal("cd", Pick(RuleField.Rating, RuleOp.AtMost, 2));
        Assert.Equal("b", Pick(RuleField.Plays, RuleOp.Exactly, 3));
        Assert.Equal("a", Pick(RuleField.LastPlayed, RuleOp.InLast, 30));
        Assert.Equal("bcd", Pick(RuleField.LastPlayed, RuleOp.NotInLast, 30)); // never counts too
        Assert.Equal("c", Pick(RuleField.Date, RuleOp.InLast, 30));
        Assert.Equal("b", Pick(RuleField.Length, RuleOp.AtLeast, 10)); // minutes
        Assert.Equal("acd", Pick(RuleField.Length, RuleOp.Exactly, 3));
        Assert.Equal("ac", Pick(RuleField.Artist, RuleOp.Contains, text: "SALT"));
        Assert.Equal("a", Pick(RuleField.Artist, RuleOp.Equals, text: "saltpine "));
        Assert.Equal("bcd", Pick(RuleField.Genre, RuleOp.NotContains, text: "wave"));
        Assert.Equal("abcd", Pick(RuleField.Folder, RuleOp.Contains, text: "remix"));
        Assert.Equal("abcd", Pick(RuleField.Title, RuleOp.Contains)); // nothing typed yet
    }

    [Fact]
    public void All_or_any_order_and_limit()
    {
        SmartRule rated = new(RuleField.Rating, RuleOp.AtLeast, 4), often = new(RuleField.Plays, RuleOp.AtLeast, 5);
        Assert.Equal("a", Pick(new SmartCollection("x", [rated, often])));
        Assert.Equal("abd", Pick(new SmartCollection("x", [rated, often]) { MatchAny = true }));
        Assert.Equal("da", Pick(new SmartCollection("x", []) { Sort = SongSort.Plays, Limit = 2 }));
        Assert.Equal("abcd", Pick(new SmartCollection("x", [])));
    }

    [Fact]
    public void The_starters_do_what_their_names_say()
    {
        var s = SmartCollection.Starters().ToDictionary(c => c.Name);
        Assert.Equal("ab", Pick(s["Favourites"]));
        Assert.Equal("dab", Pick(s["Most played"]));
        Assert.Equal("c", Pick(s["Never played"]));
        Assert.Equal("c", Pick(s["New this month"]));
        Assert.Equal("db", Pick(s["Not heard lately"])); // longest ago first
    }

    [Fact]
    public void Collections_are_kept_and_a_damaged_file_is_put_aside()
    {
        string file = P("smart.json");
        var store = new SmartCollectionStore(file);
        Assert.Equal(5, store.All.Count);
        Assert.False(File.Exists(file)); // nothing to save until something changes
        var mine = store.Put(new SmartCollection("Favourites", [new(RuleField.Artist, RuleOp.Contains, Text: "Saltpine")]) { MatchAny = true, Limit = 7 });
        Assert.Equal("Favourites 2", mine.Name);
        store.Delete(store.All[0]);
        mine = store.Put(mine with { Name = "Favourites" }, mine);

        var later = new SmartCollectionStore(file);
        Assert.Equal(5, later.All.Count);
        var back = later.All.Single(c => c.Name == "Favourites");
        Assert.Equal((true, 7, mine.Rules[0]), (back.MatchAny, back.Limit, back.Rules[0]));

        File.WriteAllText(file, "[{");
        Assert.NotNull(new SmartCollectionStore(file).Problem);
        Assert.Single(Directory.GetFiles(_dir, "*.damaged-*"));
    }
}
