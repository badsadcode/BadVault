using System.IO;

namespace BadVault.Services;

/// <summary>Blocked: it stays where it is, and <see cref="PlannedMove.Note"/> says why.</summary>
public enum MoveState { Moves, Stays, Blocked }

/// <param name="Root">The music folder the song is in, ending in a backslash. It never leaves it.</param>
/// <param name="To">Where it goes (where it is, unless it <see cref="MoveState.Moves"/>).</param>
/// <param name="Beside">Files that belong to it and go along: lyrics and pictures with the same name.</param>
public sealed record PlannedMove(string From, string To, string Root, MoveState State, string Note, IReadOnlyList<(string From, string To)> Beside);

/// <summary>
/// Works out where songs would go with a pattern. It only looks: nothing on the disk changes. No two songs get the same
/// name, nor a name that another file has, unless that file is a song that moves away itself.
/// Nothing moves in or out of a folder that is left alone.
/// Remembers what it saw in the folders, so planning again while the user types is quick. Use from one thread at a time.
/// </summary>
public sealed class MovePlanner(IEnumerable<string> musicFolders, IEnumerable<string> audioExtensions, IEnumerable<string>? leftAlone = null)
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly string[] BesideExtensions = [".lrc", ".txt", ".jpg", ".jpeg", ".png", ".webp"];
    private const int LongestPath = 255; // Windows can do more, many players can't

    private sealed record Listing(HashSet<string> Files, Dictionary<string, string> Folders, ILookup<string, string> ByStem);

    private readonly List<string> _roots = musicFolders.Select(f => Path.GetFullPath(f).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar)
        .OrderByDescending(r => r.Length).ToList();
    private readonly List<string> _leftAlone = (leftAlone ?? []).ToList();
    private readonly HashSet<string> _audio = new(audioExtensions, Names);
    private readonly Dictionary<string, Listing> _seen = new(Names);

    private sealed class Draft(SongToMove song, string root)
    {
        public readonly SongToMove Song = song;
        public readonly string Root = root;
        public string Wanted = "";      // what the pattern says
        public string? To;              // what it gets
        public string Problem = "";
    }

    /// <param name="number">Songs that would get the same name become "Title", "Title (2)"… Otherwise the later ones stay put.</param>
    public List<PlannedMove> Plan(IReadOnlyList<SongToMove> songs, NamePattern pattern, bool number, CancellationToken cancel = default)
    {
        var spelling = new Dictionary<string, string>(Names); // new folders: "Artist" and "artist" are one, spelled as it came first
        var drafts = new List<Draft>(songs.Count);
        foreach (var song in songs.DistinctBy(s => s.Path, Names))
        {
            cancel.ThrowIfCancellationRequested();
            var d = new Draft(song, _roots.Find(r => song.Path.StartsWith(r, StringComparison.OrdinalIgnoreCase)) is { } root ? song.Path[..root.Length] : "");
            drafts.Add(d);
            string folder = Path.GetDirectoryName(song.Path)!;
            if (d.Root.Length == 0) d.Problem = "Not in one of your music folders";
            else if (LeftAlone.Covers(_leftAlone, song.Path)) d.Problem = "In a folder you leave alone";
            else if (!See(folder).Files.Contains(Path.GetFileName(song.Path))) d.Problem = "The file is gone";
            else if (pattern.Fill(song, folder.Length < d.Root.Length ? "" : folder[d.Root.Length..], out string missing) is not { } names) d.Problem = $"It has no {missing}";
            else Want(d, names, spelling);
        }

        // A song that can't move keeps its name, which another one may have counted on: go round until it all fits.
        var staying = drafts.Where(d => d.Problem.Length > 0).Select(d => d.Song.Path).ToHashSet(Names);
        while (Assign(drafts.Where(d => d.Problem.Length == 0).ToList(), staying, number, cancel)) { }

        var beside = Beside(drafts, cancel);
        return drafts.Select(d =>
        {
            string from = d.Song.Path;
            if (d.Problem.Length > 0) return new PlannedMove(from, from, d.Root, MoveState.Blocked, d.Problem, []);
            if (d.To == from) return new PlannedMove(from, from, d.Root, MoveState.Stays, "", []);
            string note = Names.Equals(d.To, d.Wanted) ? "" : "Numbered: another song has this name";
            return new PlannedMove(from, d.To!, d.Root, MoveState.Moves, note, beside.GetValueOrDefault(from) ?? []);
        }).ToList();
    }

    private void Want(Draft d, IReadOnlyList<string> names, Dictionary<string, string> spelling)
    {
        string folder = Path.GetDirectoryName(Path.Combine(d.Root, "x"))!; // the music folder without the backslash (but C:\ keeps it)
        foreach (var name in names.SkipLast(1))
        {
            var here = See(folder);
            if (here.Files.Contains(name)) { d.Problem = $"There's a file where the folder “{name}” should come"; return; }
            string path = Path.Combine(folder, here.Folders.GetValueOrDefault(name) ?? name);
            folder = spelling.TryGetValue(path, out var known) ? known : spelling[path] = path;
        }
        string file = names[^1] + Path.GetExtension(d.Song.Path);
        d.Wanted = Path.Combine(folder, file);
        if (LeftAlone.Covers(_leftAlone, d.Wanted)) d.Problem = "It would go into a folder you leave alone";
        else if (d.Wanted.Length > LongestPath) d.Problem = "The new path would be too long";
        else if (See(folder).Folders.ContainsKey(file)) d.Problem = "There's a folder with that name";
    }

    /// <summary>Give every draft a name of its own. True if some can't have one: they are marked, and it must be done again.</summary>
    private bool Assign(List<Draft> drafts, HashSet<string> staying, bool number, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var moving = drafts.Select(d => d.Song.Path).ToHashSet(Names);
        var given = new HashSet<string>(Names);
        // Free: nobody got it yet, and there is no file there, or it's a song in this plan that didn't keep it.
        bool Free(string path) => !given.Contains(path) && !staying.Contains(path) && (moving.Contains(path) || !Exists(path));
        foreach (var d in drafts) d.To = null;

        // 1. A song that has the right name already keeps it.
        foreach (var d in drafts.Where(d => Names.Equals(d.Song.Path, d.Wanted))) { d.To = d.Wanted; given.Add(d.Wanted); }
        // 2. So does one that is "Title (2)" while "Title" is another song, or planning twice would shuffle them.
        foreach (var same in drafts.Where(d => d.To is null).GroupBy(d => d.Wanted, Names).ToList())
        {
            var numbered = same.Select(d => (Draft: d, N: NumberOf(d.Song.Path, d.Wanted))).Where(x => x.N > 0).OrderBy(x => x.N).Select(x => x.Draft).ToList();
            if (numbered.Count == 0) continue;
            if (numbered.Count == same.Count() && Free(same.Key)) { numbered[0].To = numbered[0].Wanted; given.Add(same.Key); numbered.RemoveAt(0); }
            foreach (var d in numbered) if (given.Add(d.Song.Path)) d.To = d.Song.Path;
        }
        // 3. The others take what is free.
        bool stuck = false;
        var next = new Dictionary<string, int>(Names);
        foreach (var d in drafts.Where(d => d.To is null))
        {
            string to = d.Wanted;
            if (!Free(to) && number)
            {
                int n = next.GetValueOrDefault(d.Wanted, 2);
                while (!Free(to = Numbered(d.Wanted, n))) n++;
                next[d.Wanted] = n + 1;
            }
            if (Free(to)) { d.To = to; given.Add(to); continue; }
            d.Problem = moving.Contains(to) || given.Contains(to) ? "Another song has that name" : "There's already a file with that name";
            staying.Add(d.Song.Path);
            stuck = true;
        }
        return stuck;
    }

    private static string Numbered(string path, int n) => Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)} ({n}){Path.GetExtension(path)}");

    /// <summary>2 if path is "Title (2).mp3" and wanted is "Title.mp3" next to it; 0 if it isn't like that.</summary>
    private static int NumberOf(string path, string wanted)
    {
        string name = Path.GetFileNameWithoutExtension(path), start = Path.GetFileNameWithoutExtension(wanted) + " (";
        return name.StartsWith(start, StringComparison.OrdinalIgnoreCase) && name.EndsWith(')') && int.TryParse(name[start.Length..^1], out int n) && n > 1
               && Names.Equals(Numbered(wanted, n), path) ? n : 0;
    }

    /// <summary>Lyrics and pictures named after a song, and where they go. Only if it's clear whose they are and there is room.</summary>
    private Dictionary<string, List<(string From, string To)>> Beside(List<Draft> drafts, CancellationToken cancel)
    {
        var all = new List<(string Song, string From, string To)>();
        foreach (var d in drafts.Where(d => d.Problem.Length == 0 && d.To != d.Song.Path))
        {
            cancel.ThrowIfCancellationRequested();
            string folder = Path.GetDirectoryName(d.Song.Path)!;
            var same = See(folder).ByStem[Path.GetFileNameWithoutExtension(d.Song.Path).ToLowerInvariant()].ToList();
            if (same.Count(f => _audio.Contains(Path.GetExtension(f))) != 1) continue; // song.mp3 and song.wav: whose lyrics?
            string stem = Path.Combine(Path.GetDirectoryName(d.To)!, Path.GetFileNameWithoutExtension(d.To)!);
            foreach (var f in same.Where(f => BesideExtensions.Contains(Path.GetExtension(f), Names)))
                all.Add((d.Song.Path, Path.Combine(folder, f), stem + Path.GetExtension(f)));
        }
        while (true) // one that has to stay can be in the way of another
        {
            var leaving = all.Select(b => b.From).ToHashSet(Names);
            var taken = new HashSet<string>(Names);
            var fits = all.Where(b => (leaving.Contains(b.To) || !Exists(b.To)) && taken.Add(b.To)).ToList();
            if (fits.Count == all.Count) return all.GroupBy(b => b.Song, Names).ToDictionary(g => g.Key, g => g.Select(b => (b.From, b.To)).ToList(), Names);
            all = fits;
        }
    }

    // ------------------------------------------------------------------ what is on the disk

    private bool Exists(string path)
    {
        var folder = See(Path.GetDirectoryName(path)!);
        string name = Path.GetFileName(path);
        return folder.Files.Contains(name) || folder.Folders.ContainsKey(name);
    }

    private Listing See(string folder)
    {
        if (_seen.TryGetValue(folder, out var l)) return l;
        var files = new HashSet<string>(Names);
        var folders = new Dictionary<string, string>(Names);
        try
        {
            if (Directory.Exists(folder))
                foreach (var e in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                    if (e is DirectoryInfo) folders[e.Name] = e.Name; else files.Add(e.Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* moving there will fail, and say so */ }
        return _seen[folder] = new(files, folders, files.ToLookup(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant()));
    }
}
