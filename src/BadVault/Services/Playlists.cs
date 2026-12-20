using System.Globalization;
using System.IO;
using System.Text;

namespace BadVault.Services;

/// <summary>A song in a playlist: where it is, and what it was called (shown while the file is missing).</summary>
public sealed record PlaylistEntry(string Path, string Title = "", double Seconds = 0);

/// <summary>Reading and writing .m3u / .m3u8, the playlist format nearly every player knows.</summary>
public static class M3u
{
    public static readonly string[] Extensions = [".m3u8", ".m3u"];

    /// <param name="folder">Where the playlist file is: relative paths start there.</param>
    public static (string? Name, List<PlaylistEntry> Entries) Parse(string text, string folder)
    {
        string? name = null;
        var entries = new List<PlaylistEntry>();
        string title = "";
        double seconds = 0;
        foreach (var raw in text.TrimStart('﻿').Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                // #EXTINF:123,Artist - Title   (some write attributes after the number: 123 tvg-id="x",Title)
                int comma = line.IndexOf(',');
                string number = (comma < 0 ? line[8..] : line[8..comma]).Trim().Split(' ')[0];
                double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds);
                title = comma < 0 ? "" : line[(comma + 1)..].Trim();
                continue;
            }
            if (line.StartsWith("#PLAYLIST:", StringComparison.OrdinalIgnoreCase)) { name = line[10..].Trim(); continue; }
            if (line[0] == '#') continue;
            if (Resolve(line, folder) is { } path) entries.Add(new PlaylistEntry(path, title, Math.Max(0, seconds)));
            title = "";
            seconds = 0;
        }
        return (string.IsNullOrEmpty(name) ? null : name, entries);
    }

    /// <param name="relativeTo">Write paths relative to this folder where possible, so the playlist can move along with the
    /// music. Null: full paths.</param>
    public static string Write(string name, IEnumerable<PlaylistEntry> entries, string? relativeTo = null)
    {
        var s = new StringBuilder("#EXTM3U\n#PLAYLIST:").Append(OneLine(name)).Append('\n');
        foreach (var e in entries)
        {
            s.Append("#EXTINF:").Append(e.Seconds > 0 ? Math.Round(e.Seconds).ToString("0", CultureInfo.InvariantCulture) : "-1").Append(',').Append(OneLine(e.Title)).Append('\n');
            string path = relativeTo is null ? e.Path : Path.GetRelativePath(relativeTo, e.Path);
            if (path.StartsWith('#')) path = "." + Path.DirectorySeparatorChar + path; // or it would read as a comment
            s.Append(path).Append('\n');
        }
        return s.ToString();
    }

    /// <summary>Read a playlist file. Old .m3u files are in the Windows code page rather than UTF-8.</summary>
    public static (string? Name, List<PlaylistEntry> Entries) Load(string file)
    {
        var bytes = File.ReadAllBytes(file);
        string text;
        try { text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            text = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage is > 0 and var page ? page : 1252).GetString(bytes);
        }
        return Parse(text, Path.GetDirectoryName(Path.GetFullPath(file))!);
    }

    private static string? Resolve(string line, string folder)
    {
        try
        {
            if (line.Contains("://"))
                return Uri.TryCreate(line, UriKind.Absolute, out var uri) && uri.IsFile ? Path.GetFullPath(uri.LocalPath) : null; // a web stream
            return Path.GetFullPath(line.Replace('\\', Path.DirectorySeparatorChar), folder);
        }
        catch { return null; }
    }

    private static string OneLine(string s) => s.Replace('\r', ' ').Replace('\n', ' ');
}

public sealed class Playlist
{
    public required string Name { get; set; }
    public required string File { get; set; }
    public List<PlaylistEntry> Entries { get; init; } = new();
}

/// <summary>
/// The user's playlists: one .m3u8 per playlist in the data folder's "playlists", so any other player can open them.
/// A song is in a playlist once. Deleted playlists move to a "deleted" folder in there. WPF-free and unit-tested.
/// </summary>
public sealed class PlaylistStore
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly string _folder;
    private readonly List<Playlist> _all = new();

    public IReadOnlyList<Playlist> All => _all;

    public PlaylistStore(string folder)
    {
        _folder = folder;
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.GetFiles(folder, "*.m3u8").Where(f => !AtomicFile.IsTempFile(f)))
        {
            try
            {
                var (name, entries) = M3u.Load(file);
                _all.Add(new Playlist { Name = name ?? Path.GetFileNameWithoutExtension(file), File = file, Entries = entries.DistinctBy(e => e.Path, Paths).ToList() });
            }
            catch { /* can't be read now: not listed, and not touched */ }
        }
        SortByName();
    }

    /// <summary>A new playlist. A name that's taken gets a number: "Road trip 2".</summary>
    public Playlist Create(string name, IEnumerable<PlaylistEntry> entries)
    {
        name = FreeName(name, null);
        var p = new Playlist { Name = name, File = FreeFile(name), Entries = entries.DistinctBy(e => e.Path, Paths).ToList() };
        _all.Add(p);
        SortByName();
        Save(p);
        return p;
    }

    public void Rename(Playlist p, string name)
    {
        p.Name = FreeName(name, p);
        SortByName();
        Save(p); // the name is in the file; the file keeps its own name
    }

    /// <summary>Add songs at the end. Returns how many weren't in it yet.</summary>
    public int Add(Playlist p, IEnumerable<PlaylistEntry> entries)
    {
        var known = p.Entries.Select(e => e.Path).ToHashSet(Paths);
        var add = entries.Where(e => known.Add(e.Path)).ToList();
        p.Entries.AddRange(add);
        if (add.Count > 0) Save(p);
        return add.Count;
    }

    public void Remove(Playlist p, IEnumerable<string> paths)
    {
        var gone = paths.ToHashSet(Paths);
        if (p.Entries.RemoveAll(e => gone.Contains(e.Path)) > 0) Save(p);
    }

    /// <summary>Put a song right before another one (null: at the end).</summary>
    public void MoveBefore(Playlist p, string path, string? before)
    {
        int from = p.Entries.FindIndex(e => Paths.Equals(e.Path, path));
        if (from < 0 || Paths.Equals(path, before)) return;
        var entry = p.Entries[from];
        p.Entries.RemoveAt(from);
        int to = before is null ? -1 : p.Entries.FindIndex(e => Paths.Equals(e.Path, before));
        p.Entries.Insert(to < 0 ? p.Entries.Count : to, entry);
        Save(p);
    }

    public void Delete(Playlist p)
    {
        _all.Remove(p);
        try
        {
            if (!File.Exists(p.File)) return;
            string bin = Directory.CreateDirectory(Path.Combine(_folder, "deleted")).FullName;
            File.Move(p.File, Path.Combine(bin, $"{Path.GetFileNameWithoutExtension(p.File)} {DateTime.Now:yyyyMMdd-HHmmss-fff}.m3u8"));
        }
        catch { /* it comes back at the next start */ }
    }

    /// <summary>We moved these songs (where it was → where it is). Returns how many entries changed.</summary>
    public int Move(IReadOnlyDictionary<string, string> moved)
    {
        int changed = 0;
        foreach (var p in _all)
        {
            int before = changed;
            for (int i = 0; i < p.Entries.Count; i++)
                if (moved.TryGetValue(p.Entries[i].Path, out var to)) { p.Entries[i] = p.Entries[i] with { Path = to }; changed++; }
            if (changed == before) continue;
            var once = p.Entries.DistinctBy(e => e.Path, Paths).ToList();
            if (once.Count < p.Entries.Count) { p.Entries.Clear(); p.Entries.AddRange(once); }
            Save(p);
        }
        return changed;
    }

    /// <summary>
    /// Songs that were moved: an entry whose file is gone follows it to the one library song with the same file name and
    /// length. Returns how many entries were mended.
    /// </summary>
    public int Follow(IReadOnlyList<Song> library)
    {
        var known = library.Select(s => s.Path).ToHashSet(Paths);
        ILookup<string, Song>? byName = null;
        int mended = 0;
        foreach (var p in _all)
        {
            bool changed = false;
            for (int i = 0; i < p.Entries.Count; i++)
            {
                var e = p.Entries[i];
                if (known.Contains(e.Path) || e.Seconds <= 0 || File.Exists(e.Path)) continue;
                byName ??= library.ToLookup(s => Path.GetFileName(s.Path), Paths);
                var found = byName[Path.GetFileName(e.Path)].Where(s => Math.Abs(s.Tags.Seconds - e.Seconds) <= 1).Take(2).ToList();
                if (found.Count != 1 || p.Entries.Exists(o => Paths.Equals(o.Path, found[0].Path))) continue;
                p.Entries[i] = e with { Path = found[0].Path };
                changed = true;
                mended++;
            }
            if (changed) Save(p);
        }
        return mended;
    }

    private void Save(Playlist p)
    {
        try { AtomicFile.WriteAllText(p.File, M3u.Write(p.Name, p.Entries), new UTF8Encoding(false)); }
        catch { /* still in memory: the next change tries again */ }
    }

    private void SortByName() => _all.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

    private string FreeName(string name, Playlist? self)
    {
        name = name.Trim().Length > 0 ? name.Trim() : "Playlist";
        string free = name;
        for (int n = 2; _all.Exists(p => p != self && p.Name.Equals(free, StringComparison.OrdinalIgnoreCase)); n++) free = $"{name} {n}";
        return free;
    }

    private string FreeFile(string name)
    {
        string safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c)).Trim('.', ' ');
        if (safe.Length == 0) safe = "playlist";
        if (safe.Length > 80) safe = safe[..80].TrimEnd();
        string file = Path.Combine(_folder, safe + ".m3u8");
        for (int n = 2; File.Exists(file) || _all.Exists(p => Paths.Equals(p.File, file)); n++) file = Path.Combine(_folder, $"{safe} {n}.m3u8");
        return file;
    }
}
