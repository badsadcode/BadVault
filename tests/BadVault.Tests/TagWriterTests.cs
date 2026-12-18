using BadVault.Services;
using Xunit;

namespace BadVault.Tests;

/// <summary>
/// Writing tags into (generated) music files. The point of most of these: whatever happens, the file is either the old
/// one or the new one, and undo gives back exactly the bytes that were there.
/// Set BADVAULT_TAG_SAMPLES to a folder with real songs to run the round trip on copies of those too.
/// </summary>
public sealed class TagWriterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bv-tags").FullName;
    private string Undo => Path.Combine(_dir, "undo");
    public void Dispose() => Directory.Delete(_dir, true);

    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static readonly TagEdit Full = new()
    {
        Title = "Zażółć – 夜", Artist = "Saltpine; Guest", Album = "Roof Beam", AlbumArtist = "Saltpine", Genre = "Folk", Track = 3, Disc = 1, Year = 2026, Art = new(Png),
    };

    /// <summary>An mp3 of silence: 200 frames of 417 bytes, numbered inside so mixed-up audio would be noticed.</summary>
    private string Mp3(string name = "a.mp3")
    {
        var bytes = new List<byte>();
        for (int i = 0; i < 200; i++)
        {
            var frame = new byte[417];
            frame[0] = 0xFF; frame[1] = 0xFB; frame[2] = 0x90; frame[3] = 0xC4;
            frame[200] = (byte)i; frame[300] = (byte)(i * 7 % 251);
            bytes.AddRange(frame);
        }
        return Put(name, bytes.ToArray());
    }

    private string Wav(string name = "a.wav")
    {
        var data = new byte[88200];
        new Random(1).NextBytes(data);
        using var m = new MemoryStream();
        using var w = new BinaryWriter(m);
        w.Write("RIFF"u8); w.Write(36 + data.Length); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(44100); w.Write(176400); w.Write((short)4); w.Write((short)16);
        w.Write("data"u8); w.Write(data.Length); w.Write(data);
        w.Flush();
        return Put(name, m.ToArray());
    }

    private string Put(string name, byte[] bytes)
    {
        string p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, bytes);
        File.SetLastWriteTimeUtc(p, new DateTime(2025, 11, 3, 10, 0, 0, DateTimeKind.Utc));
        return p;
    }

    private string[] Litter() => Directory.GetFiles(_dir, AtomicFile.TempPrefix + "*");

    private static void CheckFull(string path)
    {
        using var f = TagLib.File.Create(path);
        var t = f.Tag;
        Assert.Equal((Full.Title, "Saltpine|Guest", "Roof Beam", "Saltpine", "Folk", 3u, 1u, 2026u),
            (t.Title, string.Join('|', t.Performers), t.Album, t.FirstAlbumArtist, t.FirstGenre, t.Track, t.Disc, t.Year));
        Assert.Equal(Png, Assert.Single(t.Pictures).Data.Data);
    }

    private void RoundTrip(string path)
    {
        byte[] before = File.ReadAllBytes(path);
        var (modified, created) = (File.GetLastWriteTimeUtc(path), File.GetCreationTimeUtc(path));
        var writer = new TagWriter(Undo);
        Assert.True(writer.Begin().Write(path, Full));
        CheckFull(path);
        Assert.Equal(modified.AddSeconds(2), File.GetLastWriteTimeUtc(path));
        Assert.Equal(created, File.GetCreationTimeUtc(path));
        Assert.False(writer.Begin().Write(path, Full)); // already like that: not touched
        Assert.Equal([path], writer.Last()!.Value.Paths);

        var (restored, failed) = writer.UndoLast(null, null, CancellationToken.None);
        Assert.Empty(failed);
        Assert.Equal([path], restored);
        Assert.True(before.AsSpan().SequenceEqual(File.ReadAllBytes(path)), "the original is back, byte for byte: " + Path.GetFileName(path));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(path));
        Assert.Null(writer.Last());
        Assert.Empty(Litter());
    }

    [Fact] public void An_mp3_gets_its_tags_and_undo_is_exact() => RoundTrip(Mp3());
    [Fact] public void A_wav_gets_its_tags_and_undo_is_exact() => RoundTrip(Wav());

    [Fact]
    public void Real_songs_too_if_there_are_any()
    {
        if (Environment.GetEnvironmentVariable("BADVAULT_TAG_SAMPLES") is not { Length: > 0 } samples) return;
        foreach (var f in Directory.GetFiles(samples))
        {
            string copy = Path.Combine(_dir, Path.GetFileName(f));
            File.Copy(f, copy);
            RoundTrip(copy);
        }
    }

    [Fact]
    public void Only_the_fields_you_changed_change_and_the_undo_data_is_small()
    {
        string a = Mp3();
        var writer = new TagWriter(Undo);
        writer.Begin().Write(a, Full);
        Assert.True(writer.Begin().Write(a, new TagEdit { Album = "Other", Genre = "" }));
        using (var f = TagLib.File.Create(a)) Assert.Equal((Full.Title, "Other", 0, 3u, 1), (f.Tag.Title, f.Tag.Album, f.Tag.Genres.Length, f.Tag.Track, f.Tag.Pictures.Length));
        Assert.True(Directory.GetFiles(Undo, "*.bin", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) < 10_000);
        Assert.True(writer.Begin().Write(a, new TagEdit { Art = new(null) }));
        using (var f = TagLib.File.Create(a)) Assert.Empty(f.Tag.Pictures);
    }

    [Fact]
    public void Undo_goes_back_one_change_at_a_time()
    {
        string a = Mp3("a.mp3"), b = Mp3("b.mp3");
        byte[] original = File.ReadAllBytes(a);
        var writer = new TagWriter(Undo);
        var first = writer.Begin();
        first.Write(a, new TagEdit { Title = "one" });
        first.Write(b, new TagEdit { Title = "one" });
        Thread.Sleep(5);
        writer.Begin().Write(a, new TagEdit { Title = "two" });

        writer = new TagWriter(Undo); // also after a restart
        writer.UndoLast(null, null, default);
        using (var f = TagLib.File.Create(a)) Assert.Equal("one", f.Tag.Title);
        Assert.Equal(2, writer.UndoLast(null, null, default).Restored.Count);
        Assert.Equal(original, File.ReadAllBytes(a));
        Assert.Empty(writer.UndoLast(null, null, default).Restored);
    }

    [Fact]
    public void Undo_never_overwrites_a_file_that_was_changed_since()
    {
        string a = Mp3("a.mp3"), b = Mp3("b.mp3"), c = Mp3("c.mp3");
        var writer = new TagWriter(Undo);
        var batch = writer.Begin();
        foreach (var f in new[] { a, b, c }) batch.Write(f, Full);
        var changed = File.ReadAllBytes(a);
        changed[^1000] ^= 1;
        File.WriteAllBytes(a, changed);
        File.Delete(b);
        var (restored, failed) = writer.UndoLast(null, null, default);
        Assert.Equal([c], restored);
        Assert.Equal([a, b], failed.Select(f => f.Path).Order());
        Assert.Equal(changed, File.ReadAllBytes(a));
        Assert.False(File.Exists(b));
        Assert.Null(writer.Last()); // not in the way of older changes
        Assert.Equal(2, File.ReadAllLines(Directory.GetFiles(Undo, "files.jsonl", SearchOption.AllDirectories).Single()).Length); // but kept
        Assert.Empty(Litter());
    }

    [Fact]
    public void Files_that_cant_be_changed_are_left_exactly_as_they_were()
    {
        string locked = Mp3("protected.mp3"), broken = Put("broken.mp3", [1, 2, 3]), busy = Mp3("busy.mp3");
        byte[] before = File.ReadAllBytes(locked);
        var batch = new TagWriter(Undo).Begin();
        File.SetAttributes(locked, FileAttributes.ReadOnly);
        try { Assert.Throws<IOException>(() => batch.Write(locked, Full)); }
        finally { File.SetAttributes(locked, FileAttributes.Normal); }
        Assert.Equal(before, File.ReadAllBytes(locked));
        Assert.ThrowsAny<Exception>(() => batch.Write(broken, Full));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(broken));
        Assert.Throws<FileNotFoundException>(() => batch.Write(Path.Combine(_dir, "nope.mp3"), Full));

        // Someone is reading it, and stops after a while.
        var reader = new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.Read);
        _ = Task.Delay(400).ContinueWith(_ => reader.Dispose());
        Assert.True(batch.Write(busy, Full));
        CheckFull(busy);
        Assert.Empty(Litter());
    }

    [Fact]
    public void Cancelling_an_undo_keeps_the_rest_for_later()
    {
        string a = Mp3("a.mp3"), b = Mp3("b.mp3");
        var writer = new TagWriter(Undo);
        var batch = writer.Begin();
        batch.Write(a, Full);
        batch.Write(b, Full);
        using var stop = new CancellationTokenSource();
        var (restored, _) = writer.UndoLast(null, _ => stop.Cancel(), stop.Token);
        Assert.Equal([b], restored);
        Assert.Equal([a], writer.Last()!.Value.Paths);
        Assert.Equal([a], writer.UndoLast(null, null, default).Restored);
    }
}
