using System.Text.Json;
using BadVault.Services;
using BadVault.Services.Audio;
using Xunit;

namespace BadVault.Tests;

/// <summary>
/// The organizer. The point of most of these: no file is ever lost, overwritten or mixed up, and undo gives back exactly
/// the folders and names that were there. The "songs" are small text files that say who they are.
/// </summary>
public sealed class SongMoverTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bv-move").FullName;
    private string Music => Path.Combine(_dir, "Music");
    private string Undo => Path.Combine(_dir, "undo");
    private static readonly string[] Audio = [".mp3", ".wav"];
    private static readonly DateTime May = new(2026, 5, 14, 12, 0, 0, DateTimeKind.Utc);

    public SongMoverTests() => Directory.CreateDirectory(Music);
    public void Dispose() => Directory.Delete(_dir, true);

    private string At(string relative) => Path.Combine(Music, relative.Replace('/', Path.DirectorySeparatorChar));

    private SongToMove Song(string relative, string title = "", string artist = "", string album = "", uint track = 0, uint year = 0)
    {
        string path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "I am " + relative);
        return new(path, new SongTags { Title = title, Artist = artist, Album = album, Track = track, Year = year }, May);
    }

    /// <summary>Everything in the music folder: folders end in a slash, files have their content.</summary>
    private List<string> Tree() => Directory.GetFileSystemEntries(Music, "*", SearchOption.AllDirectories)
        .Select(p => Path.GetRelativePath(Music, p).Replace('\\', '/') + (Directory.Exists(p) ? "/" : " = " + File.ReadAllText(p))).Order(StringComparer.Ordinal).ToList();

    private static NamePattern Pattern(string text) => NamePattern.Parse(text, out string error) ?? throw new Xunit.Sdk.XunitException(error);
    private List<PlannedMove> Plan(string pattern, bool number, params SongToMove[] songs) => new MovePlanner([Music], Audio).Plan(songs, Pattern(pattern), number);
    private string Show(PlannedMove m) => Path.GetRelativePath(Music, m.To).Replace('\\', '/');
    private string Filled(string pattern, SongToMove song, string folder = "") => string.Join("/", Pattern(pattern).Fill(song, folder, out string missing) ?? ["no " + missing]);

    private SongMover.Result Go(SongMover mover, List<PlannedMove> plan)
    {
        var r = mover.Move(plan, null, null, default);
        mover.Settle(r);
        return r;
    }

    // ------------------------------------------------------------------ patterns

    [Theory]
    [InlineData("{albumartist}/{year} - {album}/{track:00} {title}", "Saltpine/2026 - Roof Beam/07 Rain")]
    [InlineData(@"{artist}\{title}", "Saltpine/Rain")]
    [InlineData("{date:yyyy-MM}/{title}", "2026-05/Rain")]
    [InlineData("{folder}/{artist} - {title}", "Old/Stuff/Saltpine - Rain")]
    [InlineData("{name}", "song (1)")]
    [InlineData("[{disc}-]{track} {title}", "7 Rain")]
    [InlineData("[{genre}/]{title}", "Rain")]
    [InlineData("{genre}/{title}", "no genre")]
    [InlineData("{ Title }", "Rain")]
    [InlineData("/../.. /{title}", "Rain")]
    public void Fills_in_patterns(string pattern, string expected)
    {
        var song = new SongToMove(At("Old/Stuff/song (1).mp3"), new SongTags { Title = "Rain", Artist = "Saltpine", Album = "Roof Beam", Track = 7, Year = 2026 }, May);
        Assert.Equal(expected, Filled(pattern, song, @"Old\Stuff"));
    }

    [Theory]
    [InlineData("AC/DC: \"Live\"", "AC-DC - 'Live'")]
    [InlineData("Who? *What*", "Who What")]
    [InlineData("a\tb\n c", "a b c")]
    [InlineData(@"..\..\Windows", "..-..-Windows")]
    [InlineData("..", "no title")]
    [InlineData("???", "no title")]
    [InlineData("con", "_con")]
    [InlineData("NUL.txt", "_NUL.txt")]
    [InlineData("Zażółć 夜 🎵", "Zażółć 夜 🎵")]
    public void Makes_names_windows_accepts(string title, string expected) => Assert.Equal(expected, Filled("{title}", new("x.mp3", new SongTags { Title = title }, May)));

    [Fact]
    public void Folders_lose_dots_and_spaces_at_the_end_and_long_names_are_cut()
    {
        Assert.Equal("Etc/x", Filled("{album}/{name}", new("x.mp3", new SongTags { Album = "Etc... " }, May)));
        string cut = Filled("{title}", new("x.mp3", new SongTags { Title = new string('a', 179) + "🎵🎵" }, May));
        Assert.Equal(new string('a', 179), cut); // not half an emoji
    }

    [Theory]
    [InlineData("")]
    [InlineData("just text")]
    [InlineData("{title")]
    [InlineData("title}")]
    [InlineData("{}")]
    [InlineData("{titel}")]
    [InlineData("{artist}/")]
    [InlineData("[{year} {title}")]
    [InlineData("{title}]")]
    [InlineData("[[{year}]] {title}")]
    [InlineData("[no field] {title}")]
    [InlineData("C:/{title}")]
    [InlineData("{title}?")]
    [InlineData("{track:xx} {title}")]
    [InlineData("{title:00}")]
    [InlineData("{date:%}/{title}")]
    public void Explains_what_is_wrong_with_a_pattern(string pattern)
    {
        Assert.Null(NamePattern.Parse(pattern, out string error));
        Assert.NotEqual("", error);
    }

    [Fact]
    public void Every_field_that_is_offered_works()
        => Assert.All(NamePattern.Fields, f => Assert.NotNull(NamePattern.Parse($"{{{f.Field}}}", out _)));

    // ------------------------------------------------------------------ plans

    [Fact]
    public void Planning_changes_nothing_and_songs_without_the_tag_stay()
    {
        var songs = new[] { Song("a.mp3", "Rain", "Saltpine"), Song("b.mp3", "Sun") };
        var before = Tree();
        var plan = Plan("{artist}/{title}", true, songs);
        Assert.Equal(before, Tree());
        Assert.Equal((MoveState.Moves, "Saltpine/Rain.mp3"), (plan[0].State, Show(plan[0])));
        Assert.Equal((MoveState.Blocked, "It has no artist"), (plan[1].State, plan[1].Note));
    }

    [Fact]
    public void Songs_with_the_same_name_are_numbered_or_stay()
    {
        var songs = new[] { Song("a.mp3", "Rain"), Song("b.mp3", "rain"), Song("c.wav", "Rain"), Song("d.mp3", "Rain") };
        Assert.Equal(["Rain.mp3", "rain (2).mp3", "Rain.wav", "Rain (3).mp3"], Plan("{title}", true, songs).Select(Show));
        var strict = Plan("{title}", false, songs);
        Assert.Equal([MoveState.Moves, MoveState.Blocked, MoveState.Moves, MoveState.Blocked], strict.Select(m => m.State));
    }

    [Fact]
    public void Organizing_twice_changes_nothing_the_second_time()
    {
        var songs = new[] { Song("x/1.mp3", "Rain", "A"), Song("x/2.mp3", "Rain", "A"), Song("y/3.mp3", "Rain", "A"), Song("4.mp3", "Sun", "b"), Song("5.mp3", "Sun", "B") };
        Go(new(Undo), Plan("{artist}/{title}", true, songs));
        var again = Directory.GetFiles(Music, "*.mp3", SearchOption.AllDirectories).Reverse()
            .Select(p => { var was = songs.First(s => "I am " + Path.GetRelativePath(Music, s.Path).Replace('\\', '/') == File.ReadAllText(p)); return was with { Path = p }; }).ToArray();
        Assert.All(Plan("{artist}/{title}", true, again), m => Assert.Equal(MoveState.Stays, m.State));
    }

    [Fact]
    public void A_number_goes_away_when_it_is_not_needed_any_more()
        => Assert.Equal("Rain.mp3", Show(Plan("{title}", true, Song("Rain (2).mp3", "Rain"))[0]));

    [Fact]
    public void Other_files_are_never_in_danger()
    {
        File.WriteAllText(At("Rain.mp3"), "a stranger");
        Directory.CreateDirectory(At("Sun.mp3"));
        File.WriteAllText(At("Saltpine"), "a file named like a folder");
        var a = Song("a.mp3", "Rain", "Saltpine");
        Assert.Equal("Rain (2).mp3", Show(Plan("{title}", true, a)[0]));
        Assert.Equal((MoveState.Blocked, "There's already a file with that name"), (Plan("{title}", false, a)[0].State, Plan("{title}", false, a)[0].Note));
        Assert.Equal(MoveState.Blocked, Plan("{title}", true, Song("b.mp3", "Sun"))[0].State);
        Assert.Equal(MoveState.Blocked, Plan("{artist}/{title}", true, a)[0].State);
    }

    [Fact]
    public void One_folder_however_it_is_spelled()
    {
        Directory.CreateDirectory(At("SALTPINE"));
        var plan = Plan("{artist}/{album}/{title}", true, Song("a.mp3", "1", "Saltpine", "Roof"), Song("b.mp3", "2", "saltpine", "ROOF"));
        Assert.Equal(["SALTPINE/Roof/1.mp3", "SALTPINE/Roof/2.mp3"], plan.Select(Show));
    }

    [Fact]
    public void Songs_outside_the_music_folders_gone_or_too_deep_stay()
    {
        string loose = Path.Combine(_dir, "loose.mp3");
        File.WriteAllText(loose, "x");
        var tags = new SongTags { Title = "T", Artist = new string('a', 200), Album = new string('b', 200) };
        var plan = Plan("{artist}/{album}/{title}", true, new(loose, tags, May), new(At("gone.mp3"), tags, May), Song("a.mp3") with { Tags = tags });
        Assert.Equal(["Not in one of your music folders", "The file is gone", "The new path would be too long"], plan.Select(m => m.Note));
    }

    [Fact]
    public void A_song_that_stays_keeps_its_name_from_the_others()
    {
        // b wants a's name, a can't leave: so b can't have it either.
        var plan = Plan("{title}", false, Song("a.mp3", ""), Song("b.mp3", "a"), Song("c.mp3", "b"));
        Assert.All(plan, m => Assert.Equal(MoveState.Blocked, m.State));
        Assert.Equal("a (2).mp3", Show(Plan("{title}", true, Song("a.mp3", ""), Song("b.mp3", "a"))[1]));
    }

    [Fact]
    public void Nothing_moves_in_or_out_of_a_folder_that_is_left_alone()
    {
        var songs = new[] { Song("Game/voice.mp3", "Voice", "X"), Song("a.mp3", "Rain", "game"), Song("b.mp3", "Sun", "Saltpine") };
        var plan = new MovePlanner([Music], Audio, [At("Game")]).Plan(songs, Pattern("{artist}/{title}"), true);
        Assert.Equal(["In a folder you leave alone", "It would go into a folder you leave alone", ""], plan.Select(m => m.Note));
        Assert.Equal([MoveState.Blocked, MoveState.Blocked, MoveState.Moves], plan.Select(m => m.State));
    }

    // ------------------------------------------------------------------ moving and undo

    [Fact]
    public void Moves_files_with_what_belongs_to_them_and_undo_puts_everything_back()
    {
        var songs = new[] { Song("in/deep/a.mp3", "Rain", "Saltpine"), Song("in/b.mp3", "Sun", "Saltpine"), Song("both.mp3", "Both", "Saltpine"), Song("both.wav", "Both", "Saltpine") };
        File.WriteAllText(At("in/deep/a.lrc"), "lyrics");
        File.WriteAllText(At("in/deep/a.jpg"), "cover");
        File.WriteAllText(At("both.lrc"), "whose?");
        File.WriteAllText(At("in/notes.txt"), "mine");
        Directory.CreateDirectory(At("empty already"));
        var before = Tree();
        var mover = new SongMover(Undo);
        var r = Go(mover, Plan("{artist}/{title}", true, songs));

        Assert.Empty(r.Failed);
        Assert.Equal(4, r.Moved.Count);
        Assert.Equal(["Saltpine/", "Saltpine/Both.mp3 = I am both.mp3", "Saltpine/Both.wav = I am both.wav", "Saltpine/Rain.jpg = cover", "Saltpine/Rain.lrc = lyrics",
            "Saltpine/Rain.mp3 = I am in/deep/a.mp3", "Saltpine/Sun.mp3 = I am in/b.mp3", "both.lrc = whose?", "empty already/", "in/", "in/notes.txt = mine"], Tree());

        Assert.Equal(4, mover.Last()!.Value.Songs);
        var back = mover.UndoLast(null, null, default)!;
        mover.Settle(back);
        Assert.Empty(back.Failed);
        Assert.Equal(before, Tree());
        Assert.Null(mover.Last());
        Assert.Empty(Directory.GetFiles(Undo));
    }

    [Fact]
    public void Songs_can_trade_names()
    {
        var songs = new[] { Song("01.mp3", "02"), Song("02.mp3", "03"), Song("03.mp3", "01"), Song("04.mp3", "05"), Song("05.mp3", "06"), Song("same.mp3", "SAME") };
        foreach (var n in new[] { "01", "02", "03" }) File.WriteAllText(At(n + ".lrc"), "words of " + n);
        var before = Tree();
        var mover = new SongMover(Undo);
        var r = Go(mover, Plan("{title}", false, songs));
        Assert.Empty(r.Failed);
        Assert.Equal(["01.lrc = words of 03", "01.mp3 = I am 03.mp3", "02.lrc = words of 01", "02.mp3 = I am 01.mp3", "03.lrc = words of 02", "03.mp3 = I am 02.mp3",
            "05.mp3 = I am 04.mp3", "06.mp3 = I am 05.mp3", "SAME.mp3 = I am same.mp3"], Tree());
        Assert.Equal(6, r.Moved.Count);
        Assert.Equal(At("02.mp3"), r.Moved[At("01.mp3")]);
        mover.Settle(mover.UndoLast(null, null, default)!);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public void A_file_that_turns_up_after_planning_is_not_overwritten()
    {
        var plan = Plan("{title}", true, Song("a.mp3", "Rain"), Song("b.mp3", "Sun"));
        File.WriteAllText(At("Rain.mp3"), "just arrived");
        var r = Go(new(Undo), plan);
        Assert.Equal([(At("a.mp3"), "There's already a file with the new name")], r.Failed);
        Assert.Equal(["Rain.mp3 = just arrived", "Sun.mp3 = I am b.mp3", "a.mp3 = I am a.mp3"], Tree());
    }

    [Fact]
    public void Undo_leaves_what_it_cannot_put_back_and_says_so()
    {
        var mover = new SongMover(Undo);
        Go(mover, Plan("new/{title}", true, Song("x.mp3", "X")));
        Go(mover, Plan("{title}", true, Song("a.mp3", "Rain"), Song("b.mp3", "Sun"), Song("c.mp3", "Wind")));
        File.WriteAllText(At("a.mp3"), "somebody else");
        File.Delete(At("Wind.mp3"));
        var r = mover.UndoLast(null, null, default)!;
        mover.Settle(r);
        Assert.Equal(2, r.Failed.Count);
        Assert.Equal(["Rain.mp3 = I am a.mp3", "a.mp3 = somebody else", "b.mp3 = I am b.mp3", "new/", "new/X.mp3 = I am x.mp3"], Tree());
        mover.Settle(mover.UndoLast(null, null, default)!); // the one before that can still be undone
        Assert.Contains("x.mp3 = I am x.mp3", Tree());
        Assert.Null(mover.Last());
    }

    [Fact]
    public void Stopping_half_way_leaves_whole_songs_that_can_be_undone()
    {
        var songs = Enumerable.Range(0, 20).Select(i => Song($"{i:00}.mp3", $"{(i + 1) % 10 + i / 10 * 10:00}")).ToArray(); // two circles of ten
        var before = Tree();
        var mover = new SongMover(Undo);
        var stop = new CancellationTokenSource();
        int n = 0;
        var r = mover.Move(Plan("{title}", false, songs), null, (_, _) => { if (++n == 4) stop.Cancel(); }, stop.Token);
        mover.Settle(r);
        Assert.Equal(10, r.Moved.Count); // the circle it was in is finished, the other one isn't started
        Assert.DoesNotContain(Tree(), f => f.Contains("moving"));
        mover.Settle(mover.UndoLast(null, null, default)!);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public void Whatever_the_songs_are_called_nothing_gets_lost()
    {
        string[] words = ["Rain", "rain", "Sun", "Rain (2)", "Rain (3)", "a", "b", ""];
        string[] patterns = ["{title}", "{artist}/{title}", "{folder}/{title}", "[{artist}/][{album}/]{name}", "{title}/{name}", "{artist}/{album}/[{track:00} ]{title}"];
        for (int seed = 0; seed < 150; seed++)
        {
            var rnd = new Random(seed);
            Directory.Delete(Music, true);
            Directory.CreateDirectory(Music);
            string Word() => words[rnd.Next(words.Length)];
            var songs = new Dictionary<string, SongToMove>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < 25; i++)
            {
                string name = $"{(rnd.Next(2) == 0 ? "" : Word().Trim() + "x/")}{(Word() is { Length: > 0 } w ? w : "z")}{Audio[rnd.Next(2)]}";
                if (!File.Exists(At(name))) songs[At(name)] = Song(name, Word(), Word(), Word(), (uint)rnd.Next(3));
                if (rnd.Next(4) == 0) File.WriteAllText(Path.ChangeExtension(At(name), ".lrc"), "lyrics " + i);
            }
            // Spelled as on the disk, like the library does: "rainx" and "Rainx" are one folder.
            songs = Directory.GetFiles(Music, "*", SearchOption.AllDirectories).Where(songs.ContainsKey).ToDictionary(f => f, f => songs[f] with { Path = f }, StringComparer.OrdinalIgnoreCase);
            var mover = new SongMover(Undo);
            var trees = new List<List<string>> { Tree() };
            for (int round = 0; round < 3; round++)
            {
                var some = songs.Values.Where(_ => rnd.Next(5) > 0).ToArray(); // the others are in the way
                var plan = Plan(patterns[rnd.Next(patterns.Length)], rnd.Next(2) == 0, some);
                var r = Go(mover, plan);
                Assert.Empty(r.Failed);
                foreach (var m in plan) if (m.State == MoveState.Moves) Assert.Equal(m.To, r.Moved[m.From]);
                var now = songs.Values.Select(s => s with { Path = r.Moved.GetValueOrDefault(s.Path) ?? s.Path }).ToList();
                songs = now.ToDictionary(s => s.Path, StringComparer.OrdinalIgnoreCase);
                Assert.All(songs.Keys, p => Assert.True(File.Exists(p)));
                trees.Add(Tree());
                Assert.Equal(Contents(trees[0]), Contents(trees[^1]));
                if (r.Moved.Count == 0) trees.RemoveAt(trees.Count - 1);
            }
            for (int i = trees.Count - 2; i >= 0; i--)
            {
                mover.Settle(mover.UndoLast(null, null, default)!);
                Assert.Equal(trees[i], Tree());
            }
            Assert.Null(mover.Last());
        }
        static List<string> Contents(List<string> tree) => tree.Where(t => t.Contains(" = ")).Select(t => t.Split(" = ")[1]).Order(StringComparer.Ordinal).ToList();
    }

    // ------------------------------------------------------------------ crashes

    /// <summary>Cut the journal off at every point, with the files as they were at that moment, and go on from there.</summary>
    [Fact]
    public void After_a_crash_at_any_moment_it_is_known_where_every_song_is()
    {
        var songs = new[] { Song("1.mp3", "2", "A"), Song("2.mp3", "1", "A"), Song("x/3.mp3", "3", "A"), Song("4.mp3", "4", "B") };
        foreach (string pattern in new[] { "{title}", "{artist}/{title}" })
        {
            var before = Tree();
            var whole = new SongMover(Undo);
            var full = whole.Move(Plan(pattern, false, songs), null, null, default);
            var lines = File.ReadAllLines(full.Journal);
            whole.Settle(full);
            whole.Settle(whole.UndoLast(null, null, default)!);
            Assert.Equal(before, Tree());

            for (int cut = 1; cut <= lines.Length; cut++)
                foreach (bool lastDone in new[] { false, true })
                {
                    Directory.CreateDirectory(Undo);
                    foreach (var (line, i) in lines.Take(cut).Select((l, i) => (JsonDocument.Parse(l).RootElement, i)))
                    {
                        if (i == cut - 1 && !lastDone) break;
                        if (line.GetProperty("Kind").GetString() == "Made") Directory.CreateDirectory(line.GetProperty("To").GetString()!);
                        else File.Move(line.GetProperty("From").GetString()!, line.GetProperty("To").GetString()!);
                    }
                    File.WriteAllText(Path.Combine(Undo, "20260101-000000-000.jsonl"), string.Join("\n", lines.Take(cut)) + "\n{\"Kind\":\"Mo"); // and half a line
                    var after = new SongMover(Undo);
                    foreach (var r in after.Unsettled())
                    {
                        foreach (var (from, to) in r.Moved) Assert.Equal("I am " + Path.GetRelativePath(Music, from).Replace('\\', '/'), File.ReadAllText(to));
                        foreach (var s in songs.Where(s => !r.Moved.ContainsKey(s.Path))) Assert.Equal("I am " + Path.GetRelativePath(Music, s.Path).Replace('\\', '/'), File.ReadAllText(s.Path));
                        after.Settle(r);
                    }
                    Assert.Empty(after.Unsettled());
                    if (after.UndoLast(null, null, default) is { } undone) { Assert.Empty(undone.Failed); after.Settle(undone); }
                    foreach (var d in new[] { "A", "B" }) if (Directory.Exists(At(d))) Directory.Delete(At(d)); // made, but nothing was in it yet
                    Assert.Equal(before, Tree());
                    if (Directory.Exists(Undo)) Directory.Delete(Undo, true);
                }
        }
    }

    [Fact]
    public void A_crash_during_undo_can_be_undone_further()
    {
        var songs = new[] { Song("1.mp3", "2"), Song("2.mp3", "1"), Song("3.mp3", "4") };
        var before = Tree();
        for (int stopAt = 1; stopAt <= 4; stopAt++)
        {
            Go(new(Undo), Plan("{title}", false, songs));
            int n = 0;
            try { new SongMover(Undo).UndoLast((_, _, _) => { if (++n == stopAt) throw new InsufficientExecutionStackException(); }, null, default); } catch (InsufficientExecutionStackException) { }
            var after = new SongMover(Undo);
            foreach (var r in after.Unsettled()) after.Settle(r);
            while (after.UndoLast(null, null, default) is { } r) after.Settle(r);
            Assert.Equal(before, Tree());
        }
    }

    // ------------------------------------------------------------------ everything that refers to songs

    [Fact]
    public void Ratings_playlists_loudness_and_the_library_go_along()
    {
        var songs = new[] { Song("1.mp3", "2", "A"), Song("2.mp3", "1", "A"), Song("3.mp3", "3", "A") };
        File.AppendAllText(At("1.mp3"), "!"); // sizes differ, as they do in life
        File.AppendAllText(At("3.mp3"), "!!!");
        var library = new MusicLibrary(Path.Combine(_dir, "music.json"), Audio, p => new SongTags { Title = File.ReadAllText(p).StartsWith("I am 3") ? "" : "tagged", Seconds = 10 });
        library.Scan([Music], null, null, default);
        var stats = new SongStats(Path.Combine(_dir, "stats.json"));
        stats.Rate([At("1.mp3")], 5);
        stats.Rate([At("3.mp3")], 3);
        stats.Rate([At("A.mp3")], 1); // a file that was there once
        var playlists = new PlaylistStore(Path.Combine(_dir, "playlists"));
        var list = playlists.Create("Mix", [new(At("2.mp3"), "two", 10), new(At("1.mp3"), "one", 10)]);
        var loudness = new LoudnessLibrary(Path.Combine(_dir, "loudness.json"), _ => null);
        loudness.Keep(At("1.mp3"), new LoudnessInfo(-10, 0.5, 10));

        var moved = Go(new(Undo), Plan("{title}", false, songs[0], songs[1], songs[2] with { Tags = new() { Title = "A" } })).Moved;
        library.Move(moved);
        stats.Move(moved);
        playlists.Move(moved);
        loudness.Move(moved);

        foreach (var s in new[] { stats, new SongStats(Path.Combine(_dir, "stats.json")) })
            Assert.Equal((0, 5, 0, 3), (s.Of(At("1.mp3")).Rating, s.Of(At("2.mp3")).Rating, s.Of(At("3.mp3")).Rating, s.Of(At("A.mp3")).Rating));
        Assert.Equal([At("1.mp3"), At("2.mp3")], list.Entries.Select(e => e.Path));
        Assert.Equal(["two", "one"], list.Entries.Select(e => e.Title));
        Assert.Equal(-10, loudness.Find(At("2.mp3"))?.Lufs);
        Assert.Null(loudness.Find(At("1.mp3")));
        Assert.Equal([("1.mp3", "tagged"), ("2.mp3", "tagged"), ("A.mp3", "A")], library.In([Music]).Select(s => (Path.GetFileName(s.Path), s.Tags.Title)));
        Assert.False(library.Scan([Music], null, null, default).AnyChange);

        // After a crash it isn't known whether the ratings were saved already: doing it again must not trade them back.
        stats.Move(moved, catchingUp: true);
        Assert.Equal((0, 5, 3), (stats.Of(At("1.mp3")).Rating, stats.Of(At("2.mp3")).Rating, stats.Of(At("A.mp3")).Rating));
    }

    [Fact]
    public void Ratings_catch_up_after_a_crash()
    {
        var songs = new[] { Song("1.mp3", "2"), Song("2.mp3", "1"), Song("3.mp3", "A") };
        File.AppendAllText(At("1.mp3"), "!");
        var stats = new SongStats(Path.Combine(_dir, "stats.json"));
        stats.Rate([At("1.mp3")], 5);
        stats.Rate([At("2.mp3")], 2);
        stats.Rate([At("3.mp3")], 3);
        new SongMover(Undo).Move(Plan("{title}", false, songs), null, null, default); // and then BadVault is gone
        stats.Move(Assert.Single(new SongMover(Undo).Unsettled()).Moved, catchingUp: true);
        Assert.Equal((2, 5, 0, 3), (stats.Of(At("1.mp3")).Rating, stats.Of(At("2.mp3")).Rating, stats.Of(At("3.mp3")).Rating, stats.Of(At("A.mp3")).Rating));
    }

    [Fact]
    public void Tag_changes_can_still_be_undone_after_a_move()
    {
        var frame = new byte[417];
        (frame[0], frame[1], frame[2], frame[3]) = (0xFF, 0xFB, 0x90, 0xC4);
        var bytes = Enumerable.Repeat(frame, 200).SelectMany(f => f).ToArray();
        File.WriteAllBytes(At("a.mp3"), bytes);
        var tags = new TagWriter(Path.Combine(_dir, "tags"));
        tags.Begin().Write(At("a.mp3"), new TagEdit { Title = "Rain" });
        var moved = Go(new(Undo), Plan("{title}", true, new SongToMove(At("a.mp3"), new SongTags { Title = "Rain" }, May))).Moved;
        tags.Moved(moved);
        Assert.Equal([At("Rain.mp3")], tags.UndoLast(null, null, default).Restored);
        Assert.Equal(bytes, File.ReadAllBytes(At("Rain.mp3")));
    }
}
