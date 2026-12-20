using System.IO;
using System.Text.Json;
using BadVault.Services.Audio;

namespace BadVault.Services;

/// <summary>
/// Remembers how loud each track is (loudness.json in the data folder) and measures new ones in the background,
/// one at a time on a low-priority thread. A changed file (size or date) is measured again. Music files are only
/// ever read. How a file is measured is passed in, so this can be tested without audio.
/// </summary>
public sealed class LoudnessLibrary
{
    private sealed record Entry(long Size, long Modified, LoudnessInfo Info);

    private readonly string _cacheFile;
    private readonly Func<string, LoudnessInfo?> _measure;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _known;
    private readonly HashSet<string> _failed = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _wanted = new();
    private bool _running;

    /// <summary>A track was measured, or turned out to be unreadable. Raised on the background thread.</summary>
    public event Action<string>? Measured;

    public LoudnessLibrary(string cacheFile, Func<string, LoudnessInfo?> measure)
    {
        _cacheFile = cacheFile;
        _measure = measure;
        _known = Load(cacheFile);
    }

    /// <summary>What we know about a track (null: not measured yet, or it changed since).</summary>
    public LoudnessInfo? Find(string path)
    {
        Entry? e;
        lock (_gate) if (!_known.TryGetValue(path, out e)) return null;
        return Stamp(path) is { } now && now == (e.Size, e.Modified) ? e.Info : null;
    }

    /// <summary>A file got new tags but the same audio: what we measured still holds.</summary>
    public void Keep(string path, LoudnessInfo info)
    {
        if (Stamp(path) is not { } stamp) return;
        lock (_gate) _known[path] = new Entry(stamp.Size, stamp.Modified, info);
        Save();
    }

    /// <summary>We moved these songs (where it was → where it is): the same sound under new paths.</summary>
    public void Move(IReadOnlyDictionary<string, string> moved)
    {
        lock (_gate)
        {
            var going = new List<(string To, Entry Entry)>();
            foreach (var (from, to) in moved) if (_known.Remove(from, out var e)) going.Add((to, e));
            foreach (var (to, e) in going) _known[to] = e; // one that doesn't fit its file isn't used: see Find
            if (going.Count == 0) return;
        }
        Save();
    }

    /// <summary>It couldn't be read this session; asking again won't help.</summary>
    public bool HasFailed(string path) { lock (_gate) return _failed.Contains(path); }

    /// <summary>Measure these, most urgent first. Replaces what was still waiting, so skipping songs doesn't pile up work.</summary>
    public void Want(IEnumerable<string> paths)
    {
        var todo = paths.Distinct(StringComparer.OrdinalIgnoreCase).Where(p => Find(p) is null).ToList();
        lock (_gate)
        {
            _wanted.Clear();
            _wanted.AddRange(todo.Where(p => !_failed.Contains(p)));
            if (_wanted.Count == 0 || _running) return;
            _running = true;
        }
        // A thread of its own: Media Foundation wants MTA (not the UI's STA), and the music playing matters more than this.
        new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Loudness" }.Start();
    }

    private void Work()
    {
        while (true)
        {
            string path;
            lock (_gate)
            {
                if (_wanted.Count == 0) { _running = false; return; }
                path = _wanted[0];
                _wanted.RemoveAt(0);
            }
            if (Find(path) is not null) continue; // measured while it was waiting

            var stamp = Stamp(path);
            LoudnessInfo? info = null;
            if (stamp is not null)
                try { info = _measure(path); } catch { /* unreadable: it plays unlevelled */ }

            lock (_gate)
            {
                if (info is null || stamp is null) _failed.Add(path);
                else _known[path] = new Entry(stamp.Value.Size, stamp.Value.Modified, info);
            }
            if (info is not null) Save();
            Measured?.Invoke(path);
        }
    }

    private static (long Size, long Modified)? Stamp(string path)
    {
        try
        {
            var f = new FileInfo(path);
            return f.Exists ? (f.Length, f.LastWriteTimeUtc.Ticks) : null;
        }
        catch { return null; }
    }

    private static Dictionary<string, Entry> Load(string file)
    {
        var known = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(file)) is { } read)
                foreach (var (path, entry) in read)
                    if (entry?.Info is not null) known[path] = entry;
        }
        catch { /* only a cache: start over */ }
        return known;
    }

    private void Save()
    {
        try
        {
            string json;
            lock (_gate) json = JsonSerializer.Serialize(_known);
            Directory.CreateDirectory(Path.GetDirectoryName(_cacheFile)!);
            AtomicFile.WriteAllText(_cacheFile, json);
        }
        catch { /* only a cache */ }
    }
}
