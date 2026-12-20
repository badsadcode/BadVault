using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BadVault.Services;

/// <summary>What a song's tags say (empty or 0: not tagged).</summary>
public sealed record SongTags
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string AlbumArtist { get; init; } = "";
    public string Genre { get; init; } = "";
    public uint Track { get; init; }
    public uint Disc { get; init; }
    public uint Year { get; init; }
    public double Seconds { get; init; }
    /// <summary>When the song was made, if the file says so (UTC).</summary>
    public DateTime? Created { get; init; }

    /// <summary>Suno writes "made with suno; created=2026-05-01T12:00:00Z; id=…" into the comment.</summary>
    public static DateTime? CreatedIn(string? comment)
    {
        const string mark = "created=";
        int at = comment?.IndexOf(mark, StringComparison.OrdinalIgnoreCase) ?? -1;
        if (at < 0) return null;
        string date = comment![(at + mark.Length)..].Split(';')[0].Trim();
        return DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d.UtcDateTime : null;
    }
}

/// <summary>One song in the library. Size and dates say whether the file changed since its tags were read.</summary>
public sealed record Song(string Path, long Size, DateTime Modified, DateTime Added, SongTags Tags)
{
    /// <summary>
    /// The song's age, as well as we can tell: the date in its tags, else the older of the file's two dates (copying a
    /// collection to a new disk makes every file look created that day, but keeps when it was last modified).
    /// </summary>
    [JsonIgnore] public DateTime Date => Tags.Created ?? (Modified < Added ? Modified : Added);
}

/// <summary>What a scan found. <see cref="Songs"/> is everything in the folders now, in order.</summary>
public sealed record ScanResult(IReadOnlyList<Song> Songs, int Added, int Changed, int Removed, IReadOnlyList<string> Unreachable)
{
    public bool AnyChange => Added + Changed + Removed > 0;
}

/// <summary>How far a scan is. <see cref="Total"/> is 0 while still looking for files.</summary>
public readonly record struct ScanProgress(int Done, int Total);

/// <summary>
/// The music library: every song in the folders the user added, with its tags, remembered in music.json in the
/// data folder so a start doesn't have to read thousands of files. <see cref="Scan"/> then compares the folders with
/// what we know and only opens files that are new or changed.
///
/// Music files are only read here (<see cref="TagWriter"/> is what changes them). A folder that can't be reached (an unplugged drive) keeps its songs.
/// WPF-free and unit-tested; reading tags is passed in. Scan on a background thread, one at a time.
/// </summary>
public sealed class MusicLibrary
{
    private const int Version = 2; // raise it when SongTags learns something new: every file is then read again
    private sealed record Cache(int Version, List<Song> Songs);

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    private readonly string _file;
    private readonly HashSet<string> _extensions;
    private readonly Func<string, SongTags?> _readTags;
    private volatile IReadOnlyList<Song> _songs;
    private volatile HashSet<string> _leftAlone = new(Paths); // full paths, with a backslash at the end

    public MusicLibrary(string cacheFile, IEnumerable<string> extensions, Func<string, SongTags?> readTags)
    {
        _file = cacheFile;
        _extensions = new(extensions, Paths);
        _readTags = readTags;
        _songs = Load(cacheFile);
    }

    public int Count => _songs.Count;

    /// <summary>Folders to pass over, with everything in them (see <see cref="LeftAlone"/>). From the next scan or <see cref="In"/> on.</summary>
    public void LeaveAlone(IEnumerable<string> folders) => _leftAlone = folders.Select(LeftAlone.Root).ToHashSet(Paths);

    private bool IsLeftAlone(string path) => _leftAlone.Any(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase));

    /// <summary>The songs we know in these folders, in library order: folder by folder, then by path.</summary>
    public List<Song> In(IReadOnlyList<string> folders)
    {
        var roots = folders.Select(Root).ToList();
        return _songs.Select(s => (Song: s, Rank: Rank(s.Path, roots))).Where(x => x.Rank >= 0 && !IsLeftAlone(x.Song.Path))
            .OrderBy(x => x.Rank).ThenBy(x => x.Song.Path, Paths).Select(x => x.Song).ToList();
    }

    /// <summary>
    /// Bring the library up to date with the folders, and save it if anything changed.
    /// </summary>
    /// <param name="progress">Called on this thread, a few times a second.</param>
    /// <param name="batch">New songs as they are read, so a first scan fills the list while it runs.</param>
    public ScanResult Scan(IReadOnlyList<string> folders, Action<ScanProgress>? progress, Action<IReadOnlyList<Song>>? batch, CancellationToken cancel)
    {
        progress?.Invoke(new(0, 0));
        var known = _songs.ToDictionary(s => s.Path, Paths);
        var songs = new List<Song>();
        var seen = new HashSet<string>(Paths);
        var unreachable = new List<string>();
        var todo = new List<(FileInfo File, int At)>(); // At: its place in songs

        foreach (var folder in folders)
        {
            var found = List(folder, cancel);
            if (found is null)
            {
                unreachable.Add(folder);
                songs.AddRange(In([folder]).Where(s => seen.Add(s.Path)));
                continue;
            }
            foreach (var f in found)
            {
                if (!seen.Add(f.FullName)) continue; // a folder inside another one
                if (known.TryGetValue(f.FullName, out var old) && old.Size == f.Length && old.Modified == f.LastWriteTimeUtc) songs.Add(old);
                else
                {
                    todo.Add((f, songs.Count));
                    songs.Add(null!);
                }
            }
        }

        int added = 0, changed = 0;
        var fresh = new List<Song>();
        long lastReport = Environment.TickCount64;
        for (int i = 0; i < todo.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var (f, at) = todo[i];
            bool isNew = !known.TryGetValue(f.FullName, out var old);
            var song = new Song(f.FullName, f.Length, f.LastWriteTimeUtc, old?.Added ?? f.CreationTimeUtc, Read(f.FullName));
            songs[at] = song;
            if (isNew) { added++; fresh.Add(song); } else changed++;

            // A first scan can take minutes: don't start over if the app is closed half way.
            if (i % 1000 == 999)
            {
                _songs = songs.Take(at + 1).Concat(_songs).DistinctBy(s => s.Path, Paths).ToList();
                Save();
            }
            if (Environment.TickCount64 - lastReport < 250) continue;
            lastReport = Environment.TickCount64;
            progress?.Invoke(new(i + 1, todo.Count));
            if (fresh.Count > 0) { batch?.Invoke(fresh); fresh = new(); }
        }

        int removed = In(folders).Count(s => !seen.Contains(s.Path));
        var result = new ScanResult(songs, added, changed, removed, unreachable);
        if (result.AnyChange) { _songs = songs.Concat(Elsewhere(folders)).ToList(); Save(); }
        return result;
    }

    /// <summary>These songs' files were changed by us: read them again. Not while a scan is running.</summary>
    public List<Song> Refresh(IEnumerable<string> paths)
    {
        var changed = new Dictionary<string, Song>(Paths);
        var known = _songs.ToDictionary(s => s.Path, Paths);
        foreach (var p in paths)
            if (known.TryGetValue(p, out var old) && new FileInfo(p) is { Exists: true } f)
                changed[p] = old with { Size = f.Length, Modified = f.LastWriteTimeUtc, Tags = Read(p) };
        if (changed.Count > 0)
        {
            _songs = _songs.Select(s => changed.GetValueOrDefault(s.Path) ?? s).ToList();
            Save();
        }
        return changed.Values.ToList();
    }

    /// <summary>We moved these songs (where it was → where it is): the same songs under new paths. Not while a scan is running.</summary>
    public void Move(IReadOnlyDictionary<string, string> moved)
    {
        if (moved.Count == 0) return;
        var arrived = moved.Values.ToHashSet(Paths);
        var songs = new List<Song>(_songs.Count);
        foreach (var s in _songs)
        {
            if (!moved.TryGetValue(s.Path, out var to))
            {
                if (!arrived.Contains(s.Path)) songs.Add(s); // else: a file that had this name once, and is gone
                continue;
            }
            // A title that is really the old file name (there's none in the tags) follows the new one.
            bool named = s.Tags.Title == Path.GetFileNameWithoutExtension(s.Path);
            songs.Add(s with { Path = to, Tags = named ? Read(to) : s.Tags });
        }
        _songs = songs.DistinctBy(s => s.Path, Paths).ToList();
        Save();
    }

    /// <summary>Forget everything outside these folders.</summary>
    public void KeepOnly(IReadOnlyList<string> folders)
    {
        _songs = In(folders);
        Save();
    }

    private IEnumerable<Song> Elsewhere(IReadOnlyList<string> folders)
    {
        var roots = folders.Select(Root).ToList();
        return _songs.Where(s => Rank(s.Path, roots) < 0);
    }

    private SongTags Read(string path)
    {
        SongTags? tags = null;
        try { tags = _readTags(path); } catch { /* broken tags: the file name will do */ }
        tags ??= new();
        return string.IsNullOrWhiteSpace(tags.Title) ? tags with { Title = Path.GetFileNameWithoutExtension(path) } : tags;
    }

    /// <summary>The audio files under a folder, sorted; null if the folder itself can't be reached.</summary>
    private List<FileInfo>? List(string folder, CancellationToken cancel)
    {
        try
        {
            var dir = new DirectoryInfo(folder);
            if (!dir.Exists) return null;
            var found = new List<FileInfo>();
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
            var alone = _leftAlone;
            if (IsLeftAlone(Root(folder))) return found;
            var files = new FileSystemEnumerable<FileInfo>(dir.FullName, (ref FileSystemEntry e) => (FileInfo)e.ToFileSystemInfo(), options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory && _extensions.Contains(Path.GetExtension(e.FileName).ToString()),
                ShouldRecursePredicate = (ref FileSystemEntry e) => alone.Count == 0 || !alone.Contains(e.ToFullPath() + Path.DirectorySeparatorChar),
            };
            foreach (var f in files)
            {
                cancel.ThrowIfCancellationRequested();
                if (!AtomicFile.IsTempFile(f.Name)) found.Add(f);
                else if (TagWriter.IsLeftover(f)) try { f.Delete(); } catch { /* next time */ }
            }
            found.Sort((a, b) => Paths.Compare(a.FullName, b.FullName));
            return found;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null; // the drive went away: don't take that for "all songs deleted"
        }
    }

    // ------------------------------------------------------------------ folders

    private static string Root(string folder) => LeftAlone.Root(folder);

    private static int Rank(string path, List<string> roots) => roots.FindIndex(r => path.StartsWith(r, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------ the file

    private static IReadOnlyList<Song> Load(string file)
    {
        try
        {
            if (File.Exists(file))
            {
                using var stream = File.OpenRead(file);
                if (JsonSerializer.Deserialize<Cache>(stream, Json) is { Version: > 0 and <= Version, Songs: { } songs } cache)
                    // From an older version: good enough to show, but no file matches size -1, so the scan reads them all again.
                    return (cache.Version == Version ? songs : songs.Select(s => s is null ? s! : s with { Size = -1 })).Where(s => s is { Path.Length: > 0, Tags: not null }).DistinctBy(s => s.Path, Paths).ToList();
            }
        }
        catch { /* damaged: the next scan rebuilds it */ }
        return [];
    }

    private void Save()
    {
        try { AtomicFile.WriteAllBytes(_file, JsonSerializer.SerializeToUtf8Bytes(new Cache(Version, _songs.ToList()), Json)); }
        catch { /* the next scan will try again */ }
    }
}
