using BadVault.Services.Audio;
using Xunit;

namespace BadVault.Tests;

/// <summary>What plays next: up next queue, list order, shuffle and repeat.</summary>
public class PlayOrderTests
{
    private sealed record Song(string Name)
    {
        public override string ToString() => Name;
    }

    private static readonly Song A = new("A"), B = new("B"), C = new("C"), D = new("D"), X = new("X"), Y = new("Y");
    private static readonly IReadOnlyList<Song> List = new[] { A, B, C, D };

    private static Song? NextOf(PlayOrder<Song> o, Song? current, bool shuffle = false, RepeatMode repeat = RepeatMode.All, bool user = false)
        => o.Next(List, current, shuffle, repeat, user).Track;

    /// <summary>Play <paramref name="steps"/> songs the way the player does: pick, start, repeat.</summary>
    private static List<Song> Run(PlayOrder<Song> o, Song start, int steps, RepeatMode repeat = RepeatMode.All)
    {
        var heard = new List<Song> { start };
        o.Started(start, false);
        var current = start;
        for (int i = 0; i < steps; i++)
        {
            var pick = o.Next(List, current, false, repeat, false);
            if (pick.Track is null) break;
            o.Started(pick.Track, pick.FromQueue);
            heard.Add(current = pick.Track);
        }
        return heard;
    }

    [Fact]
    public void Without_a_queue_the_list_plays_in_order_and_wraps_with_repeat_all()
    {
        var o = new PlayOrder<Song>();
        Assert.Equal(new[] { B, C, D, A, B }, Run(o, B, 4));
    }

    [Fact]
    public void Repeat_off_stops_at_the_end_but_the_next_button_wraps()
    {
        var o = new PlayOrder<Song>();
        Assert.Null(NextOf(o, D, repeat: RepeatMode.Off));
        Assert.Equal(A, NextOf(o, D, repeat: RepeatMode.Off, user: true));
    }

    [Fact]
    public void Queued_songs_are_a_detour_and_the_list_carries_on_where_it_was()
    {
        var o = new PlayOrder<Song>();
        o.Started(B, false);
        o.Add(new[] { X, Y });
        var heard = new List<Song>();
        var current = B;
        for (int i = 0; i < 3; i++)
        {
            var pick = o.Next(List, current, false, RepeatMode.All, false);
            o.Started(pick.Track!, pick.FromQueue);
            heard.Add(current = pick.Track!);
        }
        Assert.Equal(new[] { X, Y, C }, heard); // not "whatever follows Y in the list"
        Assert.Empty(o.UpNext);
    }

    [Fact]
    public void Play_next_goes_in_front_of_what_was_already_queued_and_keeps_its_own_order()
    {
        var o = new PlayOrder<Song>();
        o.Add(new[] { X });
        o.PlayNext(new[] { C, D });
        Assert.Equal(new[] { C, D, X }, o.UpNext);
    }

    [Fact]
    public void The_queue_comes_before_shuffle()
    {
        var o = new PlayOrder<Song>(n => 0);
        o.Add(new[] { Y });
        var pick = o.Next(List, A, shuffle: true, RepeatMode.All, userRequested: false);
        Assert.Equal(new Pick<Song>(Y, true), pick);
    }

    [Fact]
    public void Repeat_one_repeats_at_the_end_of_a_song_but_next_takes_the_queue()
    {
        var o = new PlayOrder<Song>();
        o.Add(new[] { X });
        Assert.Equal(new Pick<Song>(B, false), o.Next(List, B, false, RepeatMode.One, userRequested: false));
        Assert.Equal(new Pick<Song>(X, true), o.Next(List, B, false, RepeatMode.One, userRequested: true));
    }

    [Fact]
    public void Shuffle_never_picks_the_current_song_twice_in_a_row()
    {
        var rolls = new Queue<int>(new[] { 1, 1, 2 }); // B (current), B again, then C
        var o = new PlayOrder<Song>(n => rolls.Dequeue());
        Assert.Equal(C, NextOf(o, B, shuffle: true));
    }

    [Fact]
    public void Starting_a_queued_song_from_the_queue_view_removes_it_wherever_it_is()
    {
        var o = new PlayOrder<Song>();
        o.Started(A, false);
        o.Add(new[] { X, Y, C });
        o.Started(Y, fromQueue: true);
        Assert.Equal(new[] { X, C }, o.UpNext);
        Assert.Equal(A, o.Context); // still a detour
    }

    [Fact]
    public void Playing_a_song_from_the_list_moves_the_place_the_list_continues_from()
    {
        var o = new PlayOrder<Song>();
        o.Started(A, false);
        o.Started(C, false);
        Assert.Equal(D, NextOf(o, C));
    }

    [Fact]
    public void Move_reorders_and_clamps_past_the_end()
    {
        var o = new PlayOrder<Song>();
        o.Add(new[] { A, B, C });
        o.Move(0, 99);
        Assert.Equal(new[] { B, C, A }, o.UpNext);
        o.Move(2, 0);
        Assert.Equal(new[] { A, B, C }, o.UpNext);
        o.Move(5, 0); // nonsense: ignored
        Assert.Equal(new[] { A, B, C }, o.UpNext);
    }

    [Fact]
    public void Songs_that_leave_the_library_leave_the_queue_and_the_context()
    {
        var o = new PlayOrder<Song>();
        o.Started(B, false);
        o.Add(new[] { X, B, Y });
        o.RemoveWhere(s => s == B || s == Y);
        Assert.Equal(new[] { X }, o.UpNext);
        Assert.Null(o.Context);
    }

    [Fact]
    public void An_empty_list_and_queue_has_nothing_next()
    {
        var o = new PlayOrder<Song>();
        Assert.Equal(Pick<Song>.None, o.Next(Array.Empty<Song>(), null, false, RepeatMode.All, true));
    }
}
