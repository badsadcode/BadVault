using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace BadVault.Services;

/// <summary>New artwork: an image's bytes (jpeg or png), or null to take all artwork out.</summary>
public sealed record ArtChange(byte[]? Image);

/// <summary>What to change in a song's tags. Null leaves a field alone; "" or 0 empties it.</summary>
public sealed record TagEdit
{
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public string? AlbumArtist { get; init; }
    public string? Genre { get; init; }
    public uint? Track { get; init; }
    public uint? Disc { get; init; }
    public uint? Year { get; init; }
    public ArtChange? Art { get; init; }

    public bool IsEmpty => this == new TagEdit();
}

/// <summary>
/// Writes tags into music files, carefully. The file is copied next to itself, the copy is changed and read back, and
/// only then takes the original's place in one step: a crash or a full disk at any moment leaves a whole file.
///
/// Before that, what is needed to get the original back goes to the undo folder: the bytes that changed (tags and
/// artwork; the audio is the same in both files) and the original's checksum. Undo rebuilds the original and puts it
/// back only if the checksum agrees, so it is the same file again, bit for bit.
///
/// WPF-free and unit-tested. Use it on a background thread.
/// </summary>
public sealed class TagWriter(string undoFolder)
{
    private const string KeptPrefix = "kept-";
    private const int KeepDays = 90;
    private const long KeepBytes = 2L << 30;

    /// <summary>Part of an original file: so many bytes from the changed file, or from the saved ones.</summary>
    private sealed record Piece(bool Saved, long From, long Length);
    private sealed record Entry(string Path, string Checksum, long Modified, string SavedAs, List<Piece> Pieces);

    // ------------------------------------------------------------------ writing

    /// <summary>One go of the tag editor: everything in it is undone together.</summary>
    public sealed class Batch
    {
        private readonly string _folder;
        private int _count;

        internal Batch(string folder) => _folder = folder;

        /// <summary>Change one file. False if its tags were already like that (the file isn't touched then).</summary>
        /// <exception cref="Exception">It couldn't be done; the file is as it was.</exception>
        public bool Write(string path, TagEdit edit)
        {
            var before = new FileInfo(path);
            if (!before.Exists) throw new FileNotFoundException("The file is gone");
            if (before.IsReadOnly) throw new IOException("The file is write-protected");
            string copy = TempName(path);
            try
            {
                Patient.Open(() => { File.Copy(path, copy, overwrite: true); return true; });
                if (!Change(copy, edit)) return false;

                Directory.CreateDirectory(_folder);
                string saved = $"{++_count:00000}.bin";
                var entry = new Entry(path, Checksum(path), before.LastWriteTimeUtc.Ticks, saved, SaveDifference(path, copy, Path.Combine(_folder, saved)));
                AppendEntry(_folder, entry);

                var now = new FileInfo(path);
                if (now.Length != before.Length || now.LastWriteTimeUtc != before.LastWriteTimeUtc) throw new IOException("Something else changed the file at the same time");
                // Two seconds later than it was: other programs (backups) notice the change, and the song keeps its age.
                File.SetLastWriteTimeUtc(copy, before.LastWriteTimeUtc.AddSeconds(2));
                Swap(copy, path);
                return true;
            }
            finally { TryDelete(copy); }
        }
    }

    public Batch Begin()
    {
        Prune();
        return new Batch(Path.Combine(undoFolder, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")));
    }

    /// <summary>Apply the edit to a file and check that it stuck. False: nothing to change.</summary>
    private static bool Change(string file, TagEdit edit)
    {
        double seconds;
        using (var f = Patient.Open(() => TagLib.File.Create(file)))
        {
            seconds = f.Properties?.Duration.TotalSeconds ?? 0;
            // TagLib adds every kind of tag a format can have. Don't start ones the file never had that nobody reads.
            f.RemoveTags((TagLib.TagTypes.Id3v1 | TagLib.TagTypes.Ape | TagLib.TagTypes.MovieId | TagLib.TagTypes.DivX) & ~f.TagTypesOnDisk);
            if (!Apply(f.Tag, edit)) return false;
            f.Save();
        }
        using var back = Patient.Open(() => TagLib.File.Create(file));
        if (Math.Abs((back.Properties?.Duration.TotalSeconds ?? 0) - seconds) > 0.1) throw new InvalidDataException("The changed copy didn't come out right");
        if (Apply(back.Tag, edit)) throw new NotSupportedException("This file type can't hold all of these tags");
        return true;
    }

    /// <summary>Set the fields that differ. True if any did.</summary>
    private static bool Apply(TagLib.Tag tag, TagEdit e)
    {
        bool changed = false;
        void Text(string? now, string? want, Action<string?> set)
        {
            if (want is null || (now ?? "") == (want = want.Trim())) return;
            set(want.Length == 0 ? null : want);
            changed = true;
        }
        void Number(uint now, uint? want, Action<uint> set)
        {
            if (want is not { } n || now == n) return;
            set(n);
            changed = true;
        }
        static string[] List(string? s) => s is null ? [] : s.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        static string Joined(string[]? s) => string.Join("; ", s ?? []);

        Text(tag.Title, e.Title, v => tag.Title = v);
        Text(Joined(tag.Performers), e.Artist is null ? null : Joined(List(e.Artist)), v => tag.Performers = List(v));
        Text(tag.Album, e.Album, v => tag.Album = v);
        Text(Joined(tag.AlbumArtists), e.AlbumArtist is null ? null : Joined(List(e.AlbumArtist)), v => tag.AlbumArtists = List(v));
        Text(Joined(tag.Genres), e.Genre is null ? null : Joined(List(e.Genre)), v => tag.Genres = List(v));
        Number(tag.Track, e.Track, v => tag.Track = v);
        Number(tag.Disc, e.Disc, v => tag.Disc = v);
        Number(tag.Year, e.Year, v => tag.Year = v);
        if (e.Art is { } art)
        {
            var now = tag.Pictures ?? [];
            if (art.Image is null ? now.Length > 0 : now.Length != 1 || !now[0].Data.Data.AsSpan().SequenceEqual(art.Image))
            {
                tag.Pictures = art.Image is null ? [] : [new TagLib.Picture(new TagLib.ByteVector(art.Image)) { Type = TagLib.PictureType.FrontCover, MimeType = IsPng(art.Image) ? "image/png" : "image/jpeg" }];
                changed = true;
            }
        }
        return changed;
    }

    public static bool IsPng(ReadOnlySpan<byte> image) => image.Length > 4 && image[0] == 0x89 && image[1] == 'P' && image[2] == 'N' && image[3] == 'G';

    // ------------------------------------------------------------------ undo

    /// <summary>The last change that can be undone: when, and the files in it. Null if there is none.</summary>
    public (DateTime When, IReadOnlyList<string> Paths)? Last()
    {
        foreach (var folder in Batches().Reverse())
        {
            var entries = ReadEntries(folder);
            if (entries.Count > 0) return (Directory.GetCreationTime(folder), entries.Select(e => e.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        }
        return null;
    }

    /// <summary>
    /// Put the files of the last change back as they were. Ones that were changed, moved or deleted since are left alone
    /// and reported; what was saved of them is kept in a folder of its own.
    /// </summary>
    /// <param name="before">Called before each file: its path, how many are done, how many there are.</param>
    /// <param name="after">Called after each file, whether it worked or not.</param>
    public (List<string> Restored, List<(string Path, string Why)> Failed) UndoLast(Action<string, int, int>? before, Action<string>? after, CancellationToken cancel)
    {
        var restored = new List<string>();
        var failed = new List<(string, string)>();
        string? folder = Batches().LastOrDefault(b => ReadEntries(b).Count > 0);
        if (folder is null) return (restored, failed);
        var entries = ReadEntries(folder);
        var left = new List<Entry>();
        for (int i = entries.Count - 1; i >= 0; i--) // newest first, in case a file is in there twice
        {
            var e = entries[i];
            if (cancel.IsCancellationRequested) { left.Insert(0, e); continue; }
            try
            {
                before?.Invoke(e.Path, entries.Count - 1 - i, entries.Count);
                Restore(e, Path.Combine(folder, e.SavedAs));
                restored.Add(e.Path);
            }
            catch (OperationCanceledException) { left.Insert(0, e); }
            catch (Exception ex) { failed.Add((e.Path, ex.Message)); }
            finally { after?.Invoke(e.Path); }
        }
        // Cancelled ones are next in line again. Failed ones would stand in the way of older changes, so they leave the
        // line, but not the disk: "kept-…" still has everything, should it ever matter.
        if (failed.Count > 0)
        {
            string kept = Path.Combine(undoFolder, KeptPrefix + Path.GetFileName(folder));
            Directory.CreateDirectory(kept);
            foreach (var e in entries.Where(e => failed.Exists(f => f.Item1 == e.Path)))
            {
                File.Copy(Path.Combine(folder, e.SavedAs), Path.Combine(kept, e.SavedAs), overwrite: true);
                AppendEntry(kept, e);
            }
        }
        if (left.Count == 0) TryDeleteFolder(folder);
        else File.WriteAllLines(Path.Combine(folder, "files.jsonl"), left.Select(e => JsonSerializer.Serialize(e)));
        return (restored, failed);
    }

    /// <summary>We moved these songs (where it was → where it is): undoing their tags must find them there.</summary>
    public void Moved(IReadOnlyDictionary<string, string> moved)
    {
        if (moved.Count == 0 || !Directory.Exists(undoFolder)) return;
        foreach (var folder in Directory.GetDirectories(undoFolder))
        {
            var entries = ReadEntries(folder);
            if (!entries.Exists(e => moved.ContainsKey(e.Path))) continue;
            AtomicFile.WriteAllText(Path.Combine(folder, "files.jsonl"),
                string.Concat(entries.Select(e => JsonSerializer.Serialize(moved.TryGetValue(e.Path, out var to) ? e with { Path = to } : e) + "\n")));
        }
    }

    private static void Restore(Entry e, string savedFile)
    {
        if (!File.Exists(e.Path)) throw new FileNotFoundException("The file is gone or was moved");
        if (Checksum(e.Path) == e.Checksum) return; // the swap never happened (a crash in between): it is the original
        string copy = TempName(e.Path);
        try
        {
            using (var now = Patient.Open(() => File.OpenRead(e.Path)))
            using (var saved = File.OpenRead(savedFile))
            using (var to = new FileStream(copy, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                foreach (var p in e.Pieces)
                {
                    var from = p.Saved ? saved : now;
                    if (from.Length < p.From + p.Length) throw new InvalidDataException("The file was changed since");
                    from.Position = p.From;
                    CopyBytes(from, to, p.Length);
                }
                to.Flush(flushToDisk: true);
            }
            if (Checksum(copy) != e.Checksum) throw new InvalidDataException("The file was changed since");
            File.SetLastWriteTimeUtc(copy, new DateTime(e.Modified, DateTimeKind.Utc));
            Swap(copy, e.Path);
        }
        finally { TryDelete(copy); }
    }

    /// <summary>
    /// Save the bytes of <paramref name="original"/> that <paramref name="changed"/> doesn't have, and say how to put the
    /// original together from both. Nearly all of it is audio that is the same in both, only shifted.
    /// </summary>
    private static List<Piece> SaveDifference(string original, string changed, string saveTo)
    {
        using var a = Patient.Open(() => File.OpenRead(original));
        using var b = File.OpenRead(changed);

        // Plan 1: the same beginning and the same end, and something else in between (m4a, flac, wav).
        long max = Math.Min(a.Length, b.Length);
        long start = SameBytes(a, 0, b, 0, max);
        long end = SameBytesAtEnd(a, b, max - start);
        var plan = new List<Piece> { new(false, 0, start), new(true, 0, a.Length - start - end), new(false, b.Length - end, end) };
        var save = new List<(long From, long Length)> { (start, a.Length - start - end) };

        // Plan 2: one long stretch in the middle, tags before and after it (mp3 with old tags at its end).
        long from, length, to;
        using (var ta = TagLib.File.Create(original)) (from, length) = (ta.InvariantStartPosition, ta.InvariantEndPosition - ta.InvariantStartPosition);
        using (var tb = TagLib.File.Create(changed)) to = tb.InvariantStartPosition;
        if (from >= 0 && to >= 0 && length > start + end && from + length <= a.Length && to + length <= b.Length && SameBytes(a, from, b, to, length) == length)
        {
            long tail = a.Length - from - length;
            plan = [new(true, 0, from), new(false, to, length), new(true, from, tail)];
            save = [(0, from), (from + length, tail)];
        }

        using var s = new FileStream(saveTo, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        foreach (var part in save) { a.Position = part.From; CopyBytes(a, s, part.Length); }
        s.Flush(flushToDisk: true);
        return plan.Where(p => p.Length > 0).ToList();
    }

    // ------------------------------------------------------------------ the undo folder

    private IEnumerable<string> Batches() => Directory.Exists(undoFolder) ? Directory.GetDirectories(undoFolder).Where(d => !Path.GetFileName(d).StartsWith(KeptPrefix)).Order(StringComparer.Ordinal) : [];

    private static void AppendEntry(string folder, Entry e)
    {
        using var f = new FileStream(Path.Combine(folder, "files.jsonl"), FileMode.Append, FileAccess.Write, FileShare.Read);
        f.Write(JsonSerializer.SerializeToUtf8Bytes(e));
        f.Write("\n"u8);
        f.Flush(flushToDisk: true);
    }

    private static List<Entry> ReadEntries(string folder)
    {
        var entries = new List<Entry>();
        try
        {
            foreach (var line in File.ReadLines(Path.Combine(folder, "files.jsonl")))
                try { if (JsonSerializer.Deserialize<Entry>(line) is { Path: not null, Pieces: not null } e) entries.Add(e); }
                catch (JsonException) { /* cut off by a crash: that file wasn't changed yet */ }
        }
        catch (IOException) { }
        return entries;
    }

    /// <summary>Undo doesn't go back forever: three months, and not more than 2 GB. The latest change always stays.</summary>
    private void Prune()
    {
        long total = 0;
        foreach (var folder in Batches().Reverse().Select((f, i) => (Path: f, Latest: i == 0)))
        {
            try
            {
                total += new DirectoryInfo(folder.Path).EnumerateFiles().Sum(f => f.Length);
                if (!folder.Latest && (total > KeepBytes || Directory.GetCreationTime(folder.Path) < DateTime.Now.AddDays(-KeepDays))) TryDeleteFolder(folder.Path);
            }
            catch (IOException) { }
        }
    }

    // ------------------------------------------------------------------ files

    /// <summary>Next to the original (the swap must stay on one disk), with its extension: TagLib goes by that.</summary>
    private static string TempName(string path) => Path.Combine(Path.GetDirectoryName(path)!, $"{AtomicFile.TempPrefix}{Guid.NewGuid():N}{Path.GetExtension(path)}");

    /// <summary>
    /// A working copy left behind by a crash or a power cut: exactly our kind of name, and made over an hour ago, so no
    /// other BadVault is busy with it. The song itself is next to it, whole. The library scan deletes these.
    /// </summary>
    public static bool IsLeftover(FileInfo file)
        => AtomicFile.IsTempFile(file.Name) && Path.GetFileNameWithoutExtension(file.Name) is { } name
           && name.Length == AtomicFile.TempPrefix.Length + 32 && name[AtomicFile.TempPrefix.Length..].All(char.IsAsciiHexDigit)
           && file.CreationTimeUtc < DateTime.UtcNow.AddHours(-1);

    /// <summary>Put the finished copy in the original's place, in one step. Keeps the creation date and permissions.</summary>
    private static void Swap(string copy, string path)
    {
        using (var f = new FileStream(copy, FileMode.Open, FileAccess.ReadWrite)) f.Flush(flushToDisk: true);
        for (int i = 1; ; i++)
        {
            try { File.Replace(copy, path, null, ignoreMetadataErrors: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && File.Exists(copy) && File.Exists(path))
            {
                // Being read at the moment (measuring its loudness, a backup): wait up to ten seconds.
                if (i == 100) throw new IOException("The file is in use");
                Thread.Sleep(100);
            }
        }
    }

    private static string Checksum(string path)
    {
        using var f = Patient.Open(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16));
        return Convert.ToHexString(SHA256.HashData(f));
    }

    private static void CopyBytes(Stream from, Stream to, long count)
    {
        var buffer = new byte[1 << 16];
        while (count > 0)
        {
            int n = from.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (n == 0) throw new EndOfStreamException();
            to.Write(buffer, 0, n);
            count -= n;
        }
    }

    /// <summary>How many bytes are the same from these two places on (at most <paramref name="max"/>).</summary>
    private static long SameBytes(FileStream a, long atA, FileStream b, long atB, long max)
    {
        byte[] x = new byte[1 << 16], y = new byte[1 << 16];
        long same = 0;
        a.Position = atA;
        b.Position = atB;
        while (same < max)
        {
            int n = (int)Math.Min(x.Length, max - same);
            a.ReadExactly(x, 0, n);
            b.ReadExactly(y, 0, n);
            int equal = x.AsSpan(0, n).CommonPrefixLength(y.AsSpan(0, n));
            same += equal;
            if (equal < n) break;
        }
        return same;
    }

    private static long SameBytesAtEnd(FileStream a, FileStream b, long max)
    {
        byte[] x = new byte[1 << 16], y = new byte[1 << 16];
        long same = 0;
        while (same < max)
        {
            int n = (int)Math.Min(x.Length, max - same);
            a.Position = a.Length - same - n;
            b.Position = b.Length - same - n;
            a.ReadExactly(x, 0, n);
            b.ReadExactly(y, 0, n);
            int k = 0;
            while (k < n && x[n - 1 - k] == y[n - 1 - k]) k++;
            same += k;
            if (k < n) break;
        }
        return same;
    }

    private static void TryDelete(string file) { try { if (File.Exists(file)) File.Delete(file); } catch { /* ignored by scans */ } }
    private static void TryDeleteFolder(string folder) { try { Directory.Delete(folder, recursive: true); } catch { /* next time */ } }
}
