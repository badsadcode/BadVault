using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BadVault.Services;

/// <summary>
/// Moves and renames songs, and can take it all back. A file is never overwritten: if there is one with the new name
/// after all, the song stays. The files themselves are not opened.
///
/// Each go has a journal in the undo folder. A line is on the disk before its move is made, so whatever happens
/// (a crash, a power cut) we know where everything went. Ratings and playlists are brought up to date after the moves;
/// until <see cref="Settle"/> is called, <see cref="Unsettled"/> finds the journal at the next start, and they catch up.
///
/// WPF-free and unit-tested. Use it on a background thread, one thing at a time.
/// </summary>
public sealed class SongMover(string undoFolder)
{
    private const string KeptPrefix = "kept-";
    private const int KeepJournals = 100;
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    /// <summary>
    /// A journal line. Move: From → To is about to happen (Beside: not a song). Back: the step on line N is about to be
    /// undone. Not: the line before didn't happen. Made: this folder is new. Settled: everything that refers to the songs
    /// knows all of the above.
    /// </summary>
    private sealed record Line(string Kind, string? From = null, string? To = null, bool Beside = false, int N = 0);

    /// <param name="Moved">Where each song was before, and where it is now.</param>
    public sealed record Result(string Journal, IReadOnlyDictionary<string, string> Moved, List<(string Path, string Why)> Failed);

    // ------------------------------------------------------------------ moving

    /// <param name="before">Called before a song is touched: its path, how many are done, how many there are.</param>
    /// <param name="moved">Called after each step: from, to (the same if it failed). Songs that trade names take more than one.</param>
    /// <returns>What happened. Update what refers to the songs, then call <see cref="Settle"/>.</returns>
    public Result Move(IReadOnlyList<PlannedMove> plan, Action<string, int, int>? before, Action<string, string>? moved, CancellationToken cancel)
    {
        Directory.CreateDirectory(undoFolder);
        Prune();
        string file = Path.Combine(undoFolder, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".jsonl");
        var failed = new List<(string, string)>();
        var songs = plan.Where(p => p.State == MoveState.Moves).ToList();
        var todo = new Dictionary<string, (string From, string To, string? Song)>(Paths); // Song: set for a file beside one
        foreach (var p in songs)
        {
            todo[p.From] = (p.From, p.To, null);
            foreach (var b in p.Beside) todo[b.From] = (b.From, b.To, p.From);
        }
        var gone = new HashSet<string>(Paths); // songs that left their old place
        int done = 0;

        using (var journal = new Journal(file))
        {
            bool Step(string from, string to, string? song, string name, bool mustFinish = false)
            {
                try
                {
                    if (song is null)
                        try { before?.Invoke(from, done, songs.Count); }
                        catch (OperationCanceledException) when (mustFinish) { }
                    MakeFolder(Path.GetDirectoryName(to)!, journal);
                    journal.Write(new("Move", from, to, song is not null));
                    try { MoveFile(from, to); }
                    catch { journal.Write(new("Not")); throw; }
                    if (song is null) moved?.Invoke(from, to);
                    return true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (song is null) { failed.Add((name, ex.Message)); moved?.Invoke(from, from); }
                    return false;
                }
            }

            void Do((string From, string To, string? Song) m, bool mustFinish = false)
            {
                if (!todo.Remove(m.From)) return;
                if (m.Song is { } song) { if (gone.Contains(song)) Step(m.From, m.To, song, m.From); return; }
                if (Step(m.From, m.To, null, m.From, mustFinish)) gone.Add(m.From);
                done++;
            }

            try
            {
                foreach (var first in songs.SelectMany(p => p.Beside.Select(b => b.From).Prepend(p.From)).ToList())
                {
                    if (!todo.TryGetValue(first, out var start)) continue;
                    if (start.Song is null && cancel.IsCancellationRequested) continue; // what belongs to a moved song still follows it

                    // Another song may have to get out of the way first, and one before that…
                    var chain = new List<(string From, string To, string? Song)> { start };
                    bool circle = false;
                    while (!circle && todo.TryGetValue(chain[^1].To, out var next) && !Paths.Equals(next.From, chain[^1].From))
                        if (Paths.Equals(next.From, first)) circle = true;
                        else chain.Add(next);
                    if (!circle)
                    {
                        for (int i = chain.Count - 1; i >= 0; i--)
                            if (!cancel.IsCancellationRequested || chain[i].Song is not null) Do(chain[i]);
                        continue;
                    }

                    // They trade names. The first one steps aside for a moment, under a name that shows whose it is.
                    todo.Remove(first);
                    if (start.Song is { } of && !gone.Contains(of)) continue;
                    string aside = Aside(first);
                    if (Step(first, aside, start.Song, first))
                    {
                        for (int i = chain.Count - 1; i > 0; i--) Do(chain[i], mustFinish: true);
                        if (Step(aside, start.To, start.Song, first, mustFinish: true)) gone.Add(first);
                        else Step(aside, first, start.Song, first, mustFinish: true);
                    }
                    if (start.Song is null) done++;
                }
            }
            catch (OperationCanceledException) { /* the app is closing; what is done is in the journal */ }
        }

        foreach (var (folder, root) in songs.Where(p => gone.Contains(p.From)).Select(p => (Path.GetDirectoryName(p.From)!, p.Root)).Distinct()) RemoveEmpty(folder, root);
        return new(file, Net(Read(file), sinceSettled: true), failed);
    }

    private static string Aside(string path)
    {
        string start = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path)), extension = Path.GetExtension(path);
        for (int n = 1; ; n++)
        {
            string free = $"{start} (moving{(n == 1 ? "" : " " + n)}){extension}";
            if (!File.Exists(free) && !Directory.Exists(free)) return free;
        }
    }

    /// <summary>One step on the disk. Never replaces a file.</summary>
    private static void MoveFile(string from, string to)
    {
        bool onlyCase = Paths.Equals(from, to);
        if (!File.Exists(from)) throw new FileNotFoundException("The file is gone");
        for (int i = 1; ; i++)
        {
            if (!onlyCase && (File.Exists(to) || Directory.Exists(to))) throw new IOException("There's already a file with the new name");
            try { File.Move(from, to, overwrite: false); return; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException and not (DirectoryNotFoundException or PathTooLongException) && File.Exists(from))
            {
                // Being read at the moment (measuring its loudness, a backup): wait up to ten seconds.
                if (i == 100) throw new IOException("The file is in use, or may not be moved");
                Thread.Sleep(100);
            }
        }
    }

    private static void MakeFolder(string folder, Journal journal)
    {
        if (Directory.Exists(folder)) return;
        if (Path.GetDirectoryName(folder) is { } parent) MakeFolder(parent, journal);
        journal.Write(new("Made", To: folder));
        Directory.CreateDirectory(folder);
    }

    /// <summary>Folders that the last song left, up to (not including) the music folder. One with anything in it stays.</summary>
    private static void RemoveEmpty(string folder, string root)
    {
        while (folder.Length >= root.Length && TryRemove(folder) && Path.GetDirectoryName(folder) is { } parent) folder = parent;
    }

    private static bool TryRemove(string folder)
    {
        try
        {
            if (new DirectoryInfo(folder) is not { Exists: true } d || d.Attributes.HasFlag(FileAttributes.ReparsePoint) || d.EnumerateFileSystemInfos().Any()) return false;
            d.Delete(recursive: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // ------------------------------------------------------------------ undo

    /// <summary>The last go that can be undone: when it was and how many songs it moved. Null if there is none.</summary>
    public (DateTime When, int Songs)? Last()
    {
        foreach (var file in Journals().Reverse())
            if (Net(Read(file), sinceSettled: false).Count is > 0 and var songs) return (File.GetCreationTime(file), songs);
        return null;
    }

    /// <summary>Put the songs of the last go back where they were, newest step first. One whose old name is taken by now stays.</summary>
    /// <returns>Like <see cref="Move"/>: update what refers to the songs, then call <see cref="Settle"/>. Null: nothing to undo.</returns>
    public Result? UndoLast(Action<string, int, int>? before, Action<string, string>? moved, CancellationToken cancel)
    {
        string? file = Journals().LastOrDefault(f => Net(Read(f), sinceSettled: false).Count > 0);
        if (file is null) return null;
        var lines = Read(file);
        var steps = StepsDone(lines);
        var failed = new List<(string, string)>();
        int done = 0, total = steps.Count(s => !s.Beside);
        using (var journal = new Journal(file))
            for (int i = steps.Count - 1; i >= 0 && !cancel.IsCancellationRequested; i--)
            {
                var (n, from, to, beside) = steps[i]; // it went from → to, so now it goes to → from
                string folder = Path.GetDirectoryName(from)!;
                try
                {
                    if (!beside) before?.Invoke(to, done++, total);
                    Directory.CreateDirectory(folder);
                    journal.Write(new("Back", N: n));
                    try { MoveFile(to, from); }
                    catch { journal.Write(new("Not")); throw; }
                    if (!beside) moved?.Invoke(to, from);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    TryRemove(folder);
                    if (!beside) { failed.Add((to, ex.Message)); moved?.Invoke(to, to); }
                }
            }
        foreach (var made in lines.Where(l => l.Kind == "Made").Select(l => l.To!).Reverse()) TryRemove(made);
        return new(file, Net(Read(file), sinceSettled: true), failed);
    }

    // ------------------------------------------------------------------ after a move, and after a crash

    /// <summary>Everything that refers to the songs has been updated.</summary>
    public void Settle(Result result)
    {
        var lines = Read(result.Journal);
        using (var journal = new Journal(result.Journal))
        {
            // A crash right before the last step: say so now, while the files still tell.
            if (lines.Count > 0 && lines[^1].Kind is "Move" or "Back" && !Happened(lines, lines.Count - 1)) journal.Write(new("Not"));
            journal.Write(new("Settled"));
        }
        lines = Read(result.Journal);
        if (Net(lines, sinceSettled: false).Count == 0) TryDelete(result.Journal); // nothing moved, or all of it is back
        else if (result.Failed.Count > 0 && lines.Any(l => l.Kind == "Back"))
            // These can't go back, and would stand in the way of undoing older ones. Kept, in case it ever matters.
            try { File.Move(result.Journal, Path.Combine(undoFolder, KeptPrefix + Path.GetFileName(result.Journal)), overwrite: true); } catch (IOException) { }
    }

    /// <summary>Moves that were made but never settled, because BadVault didn't get that far. Oldest first; settle each.</summary>
    public List<Result> Unsettled()
    {
        var found = new List<Result>();
        foreach (var file in Journals())
        {
            if (Read(file) is not { Count: > 0 } lines || lines[^1].Kind == "Settled") continue;
            try { using var _ = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; } // another BadVault is at work right now
            found.Add(new(file, Net(lines, sinceSettled: true), []));
        }
        return found;
    }

    /// <summary>The steps that were made and not undone since, with their line in the journal.</summary>
    private static List<(int N, string From, string To, bool Beside)> StepsDone(List<Line> lines)
    {
        var steps = new SortedDictionary<int, (int, string, string, bool)>();
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind is not ("Move" or "Back") || !Happened(lines, i)) continue;
            if (lines[i].Kind == "Back") steps.Remove(lines[i].N);
            else steps[i] = (i, lines[i].From!, lines[i].To!, lines[i].Beside);
        }
        return steps.Values.ToList();
    }

    /// <summary>All the steps together: where each song was → where it is.</summary>
    private static Dictionary<string, string> Net(List<Line> lines, bool sinceSettled)
    {
        var was = new Dictionary<string, string>(Paths); // where it is → where it was
        for (int i = sinceSettled ? lines.FindLastIndex(l => l.Kind == "Settled") + 1 : 0; i < lines.Count; i++)
        {
            if (lines[i].Kind is not ("Move" or "Back") || !Happened(lines, i)) continue;
            var (from, to, beside) = Step(lines, i);
            if (beside) continue;
            was.Remove(from, out var origin);
            was[to] = origin ?? from;
        }
        return was.Where(w => w.Key != w.Value).ToDictionary(w => w.Value, w => w.Key, Paths);
    }

    private static (string From, string To, bool Beside) Step(List<Line> lines, int i)
        => lines[i].Kind == "Back" ? (lines[lines[i].N].To!, lines[lines[i].N].From!, lines[lines[i].N].Beside) : (lines[i].From!, lines[i].To!, lines[i].Beside);

    /// <summary>Was this step made? Yes, unless the next line says no. If there is no next line, the files tell.</summary>
    private static bool Happened(List<Line> lines, int i)
    {
        if (i + 1 < lines.Count) return lines[i + 1].Kind != "Not";
        var (from, to, _) = Step(lines, i);
        return File.Exists(to) && (Paths.Equals(from, to) || !File.Exists(from));
    }

    // ------------------------------------------------------------------ the journals

    private sealed class Journal : IDisposable
    {
        private readonly FileStream _file;

        public Journal(string file)
        {
            _file = new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            if (_file.Length == 0) return;
            _file.Position = _file.Length - 1;
            if (_file.ReadByte() != '\n') _file.WriteByte((byte)'\n'); // the last line was cut off by a crash
        }

        public void Write(Line line)
        {
            _file.Write(JsonSerializer.SerializeToUtf8Bytes(line, Json));
            _file.WriteByte((byte)'\n');
            _file.Flush(flushToDisk: true);
        }

        public void Dispose() => _file.Dispose();
    }

    private IEnumerable<string> Journals() => Directory.Exists(undoFolder)
        ? Directory.GetFiles(undoFolder, "*.jsonl").Where(f => !Path.GetFileName(f).StartsWith(KeptPrefix)).Order(StringComparer.Ordinal) : [];

    private static List<Line> Read(string file)
    {
        var lines = new List<Line>();
        try
        {
            using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            while (reader.ReadLine() is { } text)
                try { if (JsonSerializer.Deserialize<Line>(text, Json) is { } line) lines.Add(line); }
                catch (JsonException) { /* cut off by a crash: that move wasn't made yet */ }
        }
        catch (IOException) { }
        return lines;
    }

    private void Prune()
    {
        foreach (var old in Journals().SkipLast(KeepJournals).ToList()) TryDelete(old);
    }

    private static void TryDelete(string file) { try { File.Delete(file); } catch { /* next time */ } }
}
