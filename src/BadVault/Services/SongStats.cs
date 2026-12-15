using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BadVault.Services;

/// <summary>What BadVault remembers about a song that its file doesn't say. Rating 0: not rated.</summary>
public sealed record SongStat(int Rating = 0, int Plays = 0, DateTime? LastPlayed = null, long Size = 0);

/// <summary>
/// Star ratings, play counts and last played, in music-stats.json in the data folder. Unlike music.json this can't
/// be rebuilt by a scan, so it lives apart from it: emptying the music list doesn't touch it, songs that disappear
/// keep their entry, and a damaged file is put aside, never overwritten. Music files are not written to.
/// WPF-free and unit-tested. Use from one thread.
/// </summary>
public sealed class SongStats
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private static readonly SongStat Nothing = new();

    private readonly string _file;
    private readonly Dictionary<string, SongStat> _stats = new(Paths);
    private readonly bool _readOnly; // the file is there but can't be read right now: don't replace it

    /// <summary>Set when the file was damaged and has been put aside (its new name), or couldn't be opened at all.</summary>
    public string? Problem { get; }

    public SongStats(string file)
    {
        _file = file;
        if (!File.Exists(file)) return;
        try
        {
            var read = JsonSerializer.Deserialize<Dictionary<string, SongStat>>(File.ReadAllText(file), Json) ?? throw new JsonException("empty");
            foreach (var (path, stat) in read)
                if (stat is not null) _stats[path] = stat with { Rating = Math.Clamp(stat.Rating, 0, 5), Plays = Math.Max(0, stat.Plays) };
        }
        catch (JsonException)
        {
            try
            {
                string aside = $"{file}.damaged-{DateTime.Now:yyyyMMdd-HHmmss}";
                File.Move(file, aside);
                Problem = $"The music ratings file was damaged. It was kept as {Path.GetFileName(aside)}";
            }
            catch (Exception ex) { _readOnly = true; Problem = "Couldn't read the music ratings: " + ex.Message; }
        }
        catch (Exception ex) { _readOnly = true; Problem = "Couldn't read the music ratings: " + ex.Message; }
    }

    public SongStat Of(string path) => _stats.GetValueOrDefault(path) ?? Nothing;

    /// <summary>Rate songs, 1 to 5 stars (0 takes the rating away).</summary>
    public void Rate(IEnumerable<string> paths, int stars)
    {
        foreach (var p in paths) Set(p, Of(p) with { Rating = Math.Clamp(stars, 0, 5) });
        Save();
    }

    public void CountPlay(string path, DateTime whenUtc)
    {
        var s = Of(path);
        Set(path, s with { Plays = s.Plays + 1, LastPlayed = whenUtc });
        Save();
    }

    /// <summary>
    /// Songs that were moved to another folder: one we know nothing about takes over the stats of a vanished file with
    /// the same name and size. The old entry stays, in case that was only an unplugged drive.
    /// </summary>
    /// <returns>How many songs got their stats back.</returns>
    public int Adopt(IEnumerable<(string Path, long Size)> songs)
    {
        if (_stats.Count == 0) return 0;
        var byFile = _stats.Where(s => s.Value.Size > 0).ToLookup(s => (Path.GetFileName(s.Key).ToLowerInvariant(), s.Value.Size));
        int adopted = 0;
        foreach (var (path, size) in songs)
        {
            if (_stats.ContainsKey(path)) continue;
            var gone = byFile[(Path.GetFileName(path).ToLowerInvariant(), size)].Where(s => !File.Exists(s.Key)).Take(2).ToList();
            if (gone.Count != 1) continue; // none, or not clear which
            _stats[path] = gone[0].Value;
            adopted++;
        }
        if (adopted > 0) Save();
        return adopted;
    }

    private void Set(string path, SongStat stat)
    {
        try { stat = stat with { Size = new FileInfo(path) is { Exists: true } f ? f.Length : stat.Size }; } catch { /* keep the old size */ }
        if (stat.Rating == 0 && stat.Plays == 0) _stats.Remove(path); else _stats[path] = stat;
    }

    private void Save()
    {
        if (_readOnly) return;
        try { AtomicFile.WriteAllBytes(_file, JsonSerializer.SerializeToUtf8Bytes(_stats, Json)); }
        catch { /* still in memory: the next change tries again */ }
    }
}

/// <summary>
/// Decides when a song counts as played: after hearing half of it, or four minutes of a long one. Only listening
/// counts, not skipping ahead, and a song counts once each time it starts.
/// </summary>
public sealed class PlayCounter
{
    private const double LongEnough = 240;
    private double _heard;
    private bool _counted;

    public void Start() { _heard = 0; _counted = false; }

    /// <summary>Some more was heard. True at the moment the song has counted.</summary>
    /// <param name="seconds">How much, in seconds.</param>
    /// <param name="length">The song's length (0: not known yet).</param>
    public bool Heard(double seconds, double length)
    {
        _heard += seconds;
        if (_counted || length <= 0 || _heard < Math.Min(length / 2, LongEnough)) return false;
        return _counted = true;
    }
}
