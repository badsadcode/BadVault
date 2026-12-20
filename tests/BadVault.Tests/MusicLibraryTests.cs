using BadVault.Services;
using Xunit;

namespace BadVault.Tests;

/// <summary>The library cache and scanner, on real folders with pretend songs.</summary>
public sealed class MusicLibraryTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bv-music").FullName;
    private readonly List<string> _read = new(); // which files had their tags read

    public void Dispose() => Directory.Delete(_dir, true);

    private string Cache => Path.Combine(_dir, "data", "music.json");
    private string Music => Path.Combine(_dir, "music");

    private MusicLibrary Library() => new(Cache, [".mp3", ".wav"], p =>
    {
        _read.Add(Path.GetFileName(p));
        return p.Contains("broken") ? throw new IOException() : new SongTags { Title = p.Contains("untitled") ? " " : "T:" + Path.GetFileNameWithoutExtension(p), Seconds = 60 };
    });

    private string Add(string name, string content = "x")
    {
        string path = Path.Combine(Music, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static ScanResult Scan(MusicLibrary lib, params string[] folders) => lib.Scan(folders, null, null, CancellationToken.None);
    private static string[] Titles(IEnumerable<Song> songs) => songs.Select(s => s.Tags.Title).ToArray();

    [Fact]
    public void A_first_scan_reads_every_song_in_order_and_remembers_them()
    {
        Add("b.mp3"); Add("a.WAV"); Add("sub/c.mp3"); Add("cover.jpg");
        var r = Scan(Library(), Music);
        Assert.Equal(["T:a", "T:b", "T:c"], Titles(r.Songs));
        Assert.Equal((3, 0, 0), (r.Added, r.Changed, r.Removed));

        _read.Clear();
        var later = Library(); // the next start
        Assert.Equal(["T:a", "T:b", "T:c"], Titles(later.In([Music])));
        Assert.False(Scan(later, Music).AnyChange);
        Assert.Empty(_read); // not one file opened
    }

    [Fact]
    public void Folders_that_are_left_alone_are_not_music()
    {
        Add("a.mp3"); Add("Game/intro.mp3"); Add("Game/assets/voice.mp3"); Add("Game 2/b.mp3"); Add("sub/game/c.mp3");
        var lib = Library();
        Scan(lib, Music);
        _read.Clear();
        lib.LeaveAlone([Path.Combine(Music, "GAME")]);
        Assert.Equal(["T:a", "T:b", "T:c"], Titles(lib.In([Music]))); // at once, and not "Game 2"
        var r = Scan(lib, Music);
        Assert.Equal(["T:a", "T:b", "T:c"], Titles(r.Songs));
        Assert.Empty(_read);

        var later = Library();
        later.LeaveAlone([Path.Combine(Music, "Game") + Path.DirectorySeparatorChar]);
        Assert.False(Scan(later, Music).AnyChange);
        later.LeaveAlone([]);
        Assert.Equal(5, Scan(later, Music).Songs.Count);
        later.LeaveAlone([Music]);
        Assert.Empty(Scan(later, Music).Songs);
    }

    [Fact]
    public void The_list_of_folders_to_leave_alone_stays_tidy()
    {
        string P(string p) => Path.Combine(Music, p.Replace('/', Path.DirectorySeparatorChar));
        Assert.Equal([P("x"), P("Game")], LeftAlone.With([P("Game/a"), P("x"), P("game/b/c")], P("Game")));
        Assert.Equal([P("Game")], LeftAlone.With([P("Game")], P("Game/a")));
        Assert.Equal([P("Game"), P("Game 2")], LeftAlone.With([P("Game")], P("Game 2")));
        Assert.True(LeftAlone.Covers([P("Game")], P("game")));
        Assert.False(LeftAlone.Covers([P("Game")], P("Game.mp3")));
        Assert.Equal([P("Game"), P("Game/assets")], LeftAlone.Above(P("Game/assets/v.mp3"), [Music]));
        Assert.Empty(LeftAlone.Above(P("v.mp3"), [Music]));
        Assert.Empty(LeftAlone.Above(Path.Combine(_dir, "other", "v.mp3"), [Music]));
    }

    [Fact]
    public void Only_new_and_changed_files_are_read_again()
    {
        Add("a.mp3"); string b = Add("b.mp3"); Add("c.mp3");
        var lib = Library();
        var added = Scan(lib, Music).Songs.Single(s => s.Path == b).Added;
        _read.Clear();
        File.WriteAllText(b, "longer now");
        File.Delete(Path.Combine(Music, "a.mp3"));
        Add("d.mp3");
        var r = Scan(lib, Music);
        Assert.Equal((1, 1, 1), (r.Added, r.Changed, r.Removed));
        Assert.Equal(["b.mp3", "d.mp3"], _read);
        Assert.Equal(["T:b", "T:c", "T:d"], Titles(r.Songs));
        Assert.Equal(["T:b", "T:c", "T:d"], Titles(Library().In([Music])));
        Assert.Equal(added, r.Songs.Single(s => s.Path == b).Added); // still the day it arrived
    }

    [Fact]
    public void Songs_we_changed_ourselves_are_refreshed_without_a_scan()
    {
        string a = Add("a.mp3");
        Add("b.mp3");
        Add(AtomicFile.TempPrefix + "123.mp3"); // a copy the tag editor is working on
        var lib = Library();
        Assert.Equal(2, Scan(lib, Music).Songs.Count);
        File.WriteAllText(a, "new tags");
        _read.Clear();
        Assert.Equal(8, Assert.Single(lib.Refresh([a, "elsewhere.mp3"])).Size);
        Assert.Equal(["a.mp3"], _read);
        Assert.False(Scan(Library(), Music).AnyChange);
    }

    [Fact]
    public void Only_our_own_old_working_copies_are_cleaned_up()
    {
        string id = new('a', 32);
        string old = Add($"{AtomicFile.TempPrefix}{id}.mp3"), fresh = Add($"{AtomicFile.TempPrefix}{id[1..]}b.mp3"), other = Add($"{AtomicFile.TempPrefix}my song.mp3"), song = Add($"{id}.mp3");
        foreach (var f in new[] { old, other, song }) File.SetCreationTimeUtc(f, DateTime.UtcNow.AddHours(-2));
        Assert.Single(Scan(Library(), Music).Songs);
        Assert.Equal([false, true, true, true], new[] { old, fresh, other, song }.Select(File.Exists));
    }

    [Fact]
    public void An_unplugged_drive_keeps_its_songs()
    {
        Add("a.mp3");
        var lib = Library();
        Scan(lib, Music);
        Directory.Move(Music, Music + "-away");
        var r = Scan(lib, Music);
        Assert.Equal([Music], r.Unreachable);
        Assert.Equal(["T:a"], Titles(r.Songs));
        Assert.False(r.AnyChange);
        Assert.Equal(["T:a"], Titles(Library().In([Music])));
    }

    [Fact]
    public void Songs_without_usable_tags_go_by_their_file_name()
    {
        Add("broken.mp3"); Add("untitled.mp3");
        Assert.Equal(["broken", "untitled"], Titles(Scan(Library(), Music).Songs));
    }

    [Fact]
    public void Folders_inside_each_other_dont_list_songs_twice_and_similar_names_dont_mix()
    {
        Add("a.mp3"); Add("sub/b.mp3");
        string other = Directory.CreateDirectory(Music + "2").FullName;
        File.WriteAllText(Path.Combine(other, "z.mp3"), "x");
        var lib = Library();
        Assert.Equal(["T:b", "T:a"], Titles(Scan(lib, Path.Combine(Music, "sub"), Music).Songs)); // folder by folder
        Scan(lib, Music, other);
        Assert.Equal(["T:a", "T:b"], Titles(lib.In([Music])));
        lib.KeepOnly([other]);
        Assert.Equal(1, Library().Count);
    }

    [Fact]
    public void A_library_from_an_older_version_shows_at_once_and_is_read_again()
    {
        Add("a.mp3");
        Scan(Library(), Music);
        string json = File.ReadAllText(Cache);
        Assert.Contains("\"Version\":2", json);
        File.WriteAllText(Cache, json.Replace("\"Version\":2", "\"Version\":1"));
        var lib = Library();
        Assert.Equal(["T:a"], Titles(lib.In([Music])));
        Assert.Equal(1, Scan(lib, Music).Changed);
        Assert.False(Scan(Library(), Music).AnyChange);
    }

    [Fact]
    public void A_cancelled_scan_stops_and_a_damaged_cache_is_rebuilt()
    {
        Add("a.mp3");
        var lib = Library();
        Assert.Throws<OperationCanceledException>(() => lib.Scan([Music], null, null, new CancellationToken(true)));
        Scan(lib, Music);
        File.WriteAllText(Cache, "{ oops");
        var again = Library();
        Assert.Empty(again.In([Music]));
        Assert.Equal(1, Scan(again, Music).Added);
    }
}
