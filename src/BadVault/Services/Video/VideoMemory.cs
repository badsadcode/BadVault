using System.IO;
using System.Text.Json;

namespace BadVault.Services.Video;

/// <summary>
/// Where you stopped in every video, and which ones you watched last (video.json). A video you finished starts over
/// next time; one you only peeked into (under 5 seconds) starts at the beginning but still counts as watched.
/// No WPF in here, so it can be tested anywhere.
/// </summary>
public sealed class VideoMemory
{
    public sealed class Entry
    {
        public string Path { get; set; } = "";
        public double Position { get; set; }
        public double Duration { get; set; }
        public DateTime Watched { get; set; }
        public bool Finished { get; set; }
    }

    /// <summary>Older ones are forgotten.</summary>
    public const int MaxEntries = 1000;

    private readonly string _file;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public bool IsDirty { get; private set; }

    public VideoMemory(string file)
    {
        _file = file;
        try
        {
            if (!File.Exists(file)) return;
            foreach (var e in JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(file)) ?? [])
                if (e.Path.Length > 0 && double.IsFinite(e.Position) && double.IsFinite(e.Duration)) _entries[e.Path] = e;
        }
        catch
        {
            // A damaged file only costs the places: start fresh.
        }
    }

    public Entry? Find(string path) => _entries.GetValueOrDefault(path);

    /// <summary>Where to start this video: where it was stopped, or 0.</summary>
    public double ResumeAt(string path) => Find(path) is { Finished: false } e ? e.Position : 0;

    /// <summary>True when there is this little left: the credits, more or less.</summary>
    public static bool IsFinished(double position, double duration) =>
        duration > 0 && duration - position <= Math.Min(30, Math.Max(1, duration * 0.05));

    /// <summary>The video is at <paramref name="position"/> now.</summary>
    public void Note(string path, double position, double duration, DateTime now)
    {
        if (!double.IsFinite(position) || !double.IsFinite(duration) || path.Length == 0) return;
        if (!_entries.TryGetValue(path, out var e)) _entries[path] = e = new Entry { Path = path };
        e.Finished = IsFinished(position, duration);
        e.Position = e.Finished || position < 5 ? 0 : position;
        e.Duration = duration;
        e.Watched = now;
        IsDirty = true;
        if (_entries.Count > MaxEntries)
            foreach (var old in _entries.Values.OrderBy(x => x.Watched).Take(_entries.Count - MaxEntries).ToList()) _entries.Remove(old.Path);
    }

    /// <summary>Last watched first.</summary>
    public IEnumerable<Entry> Recent() => _entries.Values.OrderByDescending(e => e.Watched);

    /// <summary>A file or a whole folder moved or was renamed.</summary>
    public void Moved(string from, string to)
    {
        foreach (var e in _entries.Values.Where(e => Inside(e.Path, from)).ToList())
        {
            _entries.Remove(e.Path);
            e.Path = to + e.Path[from.Length..];
            _entries[e.Path] = e;
            IsDirty = true;
        }
    }

    /// <summary>Forget a video, or every video in a folder.</summary>
    public void Forget(string path)
    {
        foreach (var e in _entries.Values.Where(e => Inside(e.Path, path)).ToList()) { _entries.Remove(e.Path); IsDirty = true; }
    }

    public void ForgetAll()
    {
        IsDirty |= _entries.Count > 0;
        _entries.Clear();
    }

    private static bool Inside(string path, string fileOrFolder) =>
        path.Equals(fileOrFolder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(fileOrFolder.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public void Save()
    {
        if (!IsDirty) return;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_file)!);
            AtomicFile.WriteAllText(_file, JsonSerializer.Serialize(Recent().ToList(), new JsonSerializerOptions { WriteIndented = true }));
            IsDirty = false;
        }
        catch
        {
            // Best effort; it tries again with the next change.
        }
    }

    /// <summary>"12 min left", "Watched", or "" when only just started.</summary>
    public static string Left(Entry e)
    {
        if (e.Finished) return "Watched";
        if (e.Position <= 0 || e.Duration <= 0) return "";
        var left = TimeSpan.FromSeconds(e.Duration - e.Position);
        if (left.TotalMinutes < 1) return "under a minute left";
        if (left.TotalHours < 1) return $"{(int)Math.Round(left.TotalMinutes)} min left";
        return $"{(int)left.TotalHours} h {left.Minutes} min left";
    }

    /// <summary>How far, 0 to 1 (finished is 1).</summary>
    public static double Progress(Entry e) => e.Finished ? 1 : e.Duration > 0 ? Math.Clamp(e.Position / e.Duration, 0, 1) : 0;

    // ------------------------------------------------------------------ the folder

    /// <summary>The video before or after this one in its folder, in the order Explorer shows them ("Part 2" before "Part 10").</summary>
    public static string? Neighbour(string path, IEnumerable<string> folderFiles, int step)
    {
        var videos = folderFiles.Where(VideoFormats.IsVideo).OrderBy(f => System.IO.Path.GetFileName(f), NaturalOrder.Instance).ToList();
        string name = System.IO.Path.GetFileName(path); // all in one folder, however its name is written
        int at = videos.FindIndex(f => System.IO.Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return null;
        int to = at + step;
        return to >= 0 && to < videos.Count ? videos[to] : null;
    }

    /// <summary>Names with numbers in them sort by the number's value.</summary>
    public sealed class NaturalOrder : IComparer<string>
    {
        public static readonly NaturalOrder Instance = new();

        public int Compare(string? a, string? b)
        {
            a ??= ""; b ??= "";
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
                {
                    int si = i, sj = j;
                    while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                    while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                    var da = a[si..i].TrimStart('0'); var db = b[sj..j].TrimStart('0');
                    int c = da.Length != db.Length ? da.Length.CompareTo(db.Length) : string.CompareOrdinal(da, db);
                    if (c != 0) return c;
                    continue;
                }
                int k = string.Compare(a, i, b, j, 1, StringComparison.CurrentCultureIgnoreCase);
                if (k != 0) return k;
                i++; j++;
            }
            int rest = (a.Length - i).CompareTo(b.Length - j);
            return rest != 0 ? rest : string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
