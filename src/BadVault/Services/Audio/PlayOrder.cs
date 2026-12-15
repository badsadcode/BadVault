using System.Collections.ObjectModel;

namespace BadVault.Services.Audio;

public enum RepeatMode { Off, All, One }

/// <summary>What the order logic decided: the track, and whether it comes off the up next queue.</summary>
public readonly record struct Pick<T>(T? Track, bool FromQueue) where T : class
{
    public static readonly Pick<T> None = new(null, false);
}

/// <summary>
/// Decides what plays next: the <b>up next</b> queue first, then the list (in order or shuffled), with repeat.
/// WPF-free and unit-tested; the music view model owns one and tells it when a track starts.
///
/// The list carries on from <see cref="Context"/>, the last track that was played <i>from the list</i>, so
/// queued songs are a detour: play song 3, queue X and Y, and you hear 3, X, Y, 4.
/// </summary>
public sealed class PlayOrder<T> where T : class
{
    private readonly Func<int, int> _random;

    /// <param name="random">Returns a number in [0, n); tests pass a fixed sequence.</param>
    public PlayOrder(Func<int, int>? random = null)
    {
        var rng = new Random();
        _random = random ?? rng.Next;
    }

    /// <summary>The up next queue, front first. Bind to it, reorder it, remove from it.</summary>
    public ObservableCollection<T> UpNext { get; } = new();

    /// <summary>The last track played from the list (not the queue): the list continues after it.</summary>
    public T? Context { get; set; }

    // ------------------------------------------------------------------ editing the queue

    /// <summary>"Play next": these go to the front of the queue, in the order given.</summary>
    public void PlayNext(IEnumerable<T> tracks)
    {
        int i = 0;
        foreach (var t in tracks) UpNext.Insert(i++, t);
    }

    /// <summary>"Add to queue": these go to the end.</summary>
    public void Add(IEnumerable<T> tracks)
    {
        foreach (var t in tracks) UpNext.Add(t);
    }

    /// <summary>Move a queued item (clamped, so a drag past the end lands at the end).</summary>
    public void Move(int from, int to)
    {
        if (from < 0 || from >= UpNext.Count) return;
        to = Math.Clamp(to, 0, UpNext.Count - 1);
        if (from != to) UpNext.Move(from, to);
    }

    /// <summary>Forget tracks that are no longer in the library.</summary>
    public void RemoveWhere(Func<T, bool> gone)
    {
        for (int i = UpNext.Count - 1; i >= 0; i--)
            if (gone(UpNext[i])) UpNext.RemoveAt(i);
        if (Context is not null && gone(Context)) Context = null;
    }

    // ------------------------------------------------------------------ deciding

    /// <summary>
    /// What follows <paramref name="current"/>. Changes nothing; call <see cref="Started"/> once it plays.
    /// </summary>
    /// <param name="list">The visible (filtered) track list.</param>
    /// <param name="userRequested">The Next button: skips past repeat-one and wraps even with repeat off.</param>
    public Pick<T> Next(IReadOnlyList<T> list, T? current, bool shuffle, RepeatMode repeat, bool userRequested)
    {
        if (!userRequested && repeat == RepeatMode.One && current is not null) return new(current, false);
        if (UpNext.Count > 0) return new(UpNext[0], true);
        if (list.Count == 0) return Pick<T>.None;
        if (shuffle) return new(Random(list, current), false);

        int i = IndexOf(list, Context ?? current);
        if (i + 1 < list.Count) return new(list[i + 1], false);
        return repeat == RepeatMode.All || userRequested ? new(list[0], false) : Pick<T>.None;
    }

    /// <summary>A random track, never the current one (unless it's the only one).</summary>
    public T? Random(IReadOnlyList<T> list, T? current)
    {
        if (list.Count == 0) return null;
        if (list.Count == 1) return list[0];
        T pick;
        do pick = list[_random(list.Count)]; while (ReferenceEquals(pick, current));
        return pick;
    }

    /// <summary>
    /// A track started. One that came off the queue leaves it (the first copy, wherever it sits: the queue
    /// view can start any item); anything else becomes the place the list continues from.
    /// </summary>
    public void Started(T track, bool fromQueue)
    {
        if (fromQueue)
        {
            int i = UpNext.IndexOf(track);
            if (i >= 0) UpNext.RemoveAt(i);
        }
        else Context = track;
    }

    private static int IndexOf(IReadOnlyList<T> list, T? item)
    {
        if (item is null) return -1;
        for (int i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], item)) return i;
        return -1;
    }
}
